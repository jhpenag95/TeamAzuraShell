using System.Windows.Media;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>Tipos de actividad que la isla sabe mostrar (definen el orden de prioridad por defecto).</summary>
/// <remarks>
/// Orden: alertas críticas, música (interactiva), eventos importantes (cargador, temporizador), notificaciones,
/// tareas y dispositivos, y al final la información pasajera (red, volumen).
/// </remarks>
internal enum ActivityKind { Alert, Media, Battery, Timer, Stopwatch, Notification, Download, Device, Bluetooth, Network, Volume, Privacy, App, Task }

/// <summary>
/// Algo que la isla muestra: un aviso pasajero (banner) o una actividad en curso (temporizador, descarga,
/// micrófono en uso...). Lo crean las fuentes de <see cref="IslandSources"/> o cualquier parte de Azura.
/// </summary>
internal sealed class Activity
{
    public string Id = Guid.NewGuid().ToString("N");
    public ActivityKind Kind;
    public string Glyph = "\uE946";
    public string Title = "";
    public string Detail = "";
    /// <summary>Texto corto para la isla en reposo (p. ej. "4:59" o "12 MB").</summary>
    public string Short = "";
    /// <summary>Progreso 0–1; <see cref="double.NaN"/> = en curso sin total conocido; null = sin barra.</summary>
    public double? Progress;
    public Color? Tint;
    public ImageSource? Image;
    public TimeSpan Duration = TimeSpan.FromSeconds(4.5);
    public Action? Click;
    public List<(string Glyph, string Tip, Action Run)> Actions = new();
    /// <summary>Actividad en curso que el usuario puede quitar (botón ×), p. ej. una descarga que quedó a medias.</summary>
    public Action? Dismiss;
    public DateTime Time = DateTime.Now;
    /// <summary>
    /// Grupo de avisos que se reemplazan entre sí (el volumen mientras se mueve, el estado del cargador):
    /// el nuevo actualiza el visible en su sitio en vez de hacer cola, y no cuenta como repetido.
    /// </summary>
    public string? Group;
    /// <summary>Información pasajera: no se guarda en «Recientes» y, si espera demasiado en la cola, se descarta.</summary>
    public bool Transient;
    /// <summary>Progreso en anillo (temporizador, Pomodoro) en vez de barra.</summary>
    public bool Ring;
    /// <summary>Progreso anterior, para animar la barra del valor viejo al nuevo (volumen que sube o baja).</summary>
    public double? From;
    /// <summary>Prioridad: menor = más importante (por defecto, el orden de <see cref="ActivityKind"/>).</summary>
    public int Priority => (int)Kind;
}

/// <summary>
/// Centro de eventos de la isla: las fuentes publican avisos (<see cref="Post"/>) o actividades en curso
/// (<see cref="Set"/>/<see cref="End"/>) y la isla los dibuja. Todo ocurre en el hilo de la interfaz:
/// las fuentes que trabajan en otro hilo pasan por <see cref="Ui"/>.
/// </summary>
internal static class IslandHub
{
    static readonly Dictionary<string, Activity> _ongoing = new();
    static readonly List<Activity> _recent = new();

    public static Dispatcher Ui => System.Windows.Application.Current.Dispatcher;

    /// <summary>Aviso pasajero nuevo.</summary>
    public static event Action<Activity>? Banner;
    /// <summary>Cambió la lista de actividades en curso (o una de ellas).</summary>
    public static event Action? Changed;

    public static IReadOnlyList<Activity> Ongoing => _ongoing.Values.OrderBy(a => a.Priority).ThenBy(a => a.Time).ToList();
    /// <summary>Últimos avisos (los más nuevos primero), para la isla desplegada.</summary>
    public static IReadOnlyList<Activity> Recent => _recent;

    /// <summary>Última canción anunciada por la isla (para no repetirla si la app de música manda su propia notificación).</summary>
    public static (string Title, DateTime At) LastMedia = ("", DateTime.MinValue);
    /// <summary>null = aún no se sabe; false = Windows no da acceso a las notificaciones.</summary>
    public static bool? NotesAccess;

    /// <summary>
    /// ¿Ya se avisó de esto hace poco? Mismo tipo, título y detalle en los últimos 20 s, o una notificación
    /// que solo repite la canción que la isla acaba de anunciar.
    /// </summary>
    public static bool IsDuplicate(Activity a)
    {
        var now = DateTime.Now;
        if (_recent.Any(r => r.Kind == a.Kind && (now - r.Time).TotalSeconds < 20 &&
                             string.Equals(r.Title, a.Title, StringComparison.OrdinalIgnoreCase) && string.Equals(r.Detail, a.Detail, StringComparison.OrdinalIgnoreCase)))
            return true;
        if (a.Kind == ActivityKind.Notification && (LastMedia.Title?.Length ?? 0) > 2 && (now - LastMedia.At).TotalSeconds < 20 &&
            ((a.Title + " " + a.Detail).Contains(LastMedia.Title, StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    public static void Post(Activity a)
    {
        if (!Ui.CheckAccess()) { Ui.BeginInvoke(() => Post(a)); return; }
        if (a.Group == null && IsDuplicate(a)) return; // aviso repetido
        if (!a.Transient)
        {
            if (a.Group != null) _recent.RemoveAll(r => r.Group == a.Group);
            _recent.Insert(0, a);
            if (_recent.Count > 6) _recent.RemoveAt(_recent.Count - 1);
        }
        Banner?.Invoke(a);
    }

    public static void Set(Activity a)
    {
        if (!Ui.CheckAccess()) { Ui.BeginInvoke(() => Set(a)); return; }
        _ongoing[a.Id] = a;
        Changed?.Invoke();
    }

    public static void End(string id)
    {
        if (!Ui.CheckAccess()) { Ui.BeginInvoke(() => End(id)); return; }
        if (_ongoing.Remove(id)) Changed?.Invoke();
    }

    /// <summary>Quita un aviso de «Recientes».</summary>
    public static void Forget(Activity a) { if (_recent.Remove(a)) Changed?.Invoke(); }

    /// <summary>Vacía «Recientes».</summary>
    public static void ClearRecent() { if (_recent.Count == 0) return; _recent.Clear(); Changed?.Invoke(); }

    public static Activity? Get(string id) => _ongoing.TryGetValue(id, out var a) ? a : null;

    public static void Clear() { _ongoing.Clear(); _recent.Clear(); }
}

/// <summary>Temporizador y cronómetro propios de la isla (no dependen de ninguna app).</summary>
internal static class IslandTimers
{
    const string TimerId = "timer", WatchId = "stopwatch", PomoId = "pomodoro";
    static DateTime _timerEnd;
    static TimeSpan _timerLeft, _timerTotal;
    static bool _timerPaused;
    static DateTime _watchStart;
    static TimeSpan _watchAcc;
    static bool _watchRunning;
    static DispatcherTimer? _tick;

    public static bool TimerActive => IslandHub.Get(TimerId) != null;
    public static bool WatchActive => IslandHub.Get(WatchId) != null;
    public static bool PomoActive => IslandHub.Get(PomoId) != null;

    // Pomodoro: 4 bloques de enfoque con descansos cortos y uno largo al final
    public static TimeSpan PomoWork = TimeSpan.FromMinutes(25), PomoBreak = TimeSpan.FromMinutes(5), PomoLong = TimeSpan.FromMinutes(15);
    const int PomoRounds = 4;
    static int _pomoRound;          // 1..4
    static bool _pomoBreak, _pomoPaused;
    static DateTime _pomoEnd;
    static TimeSpan _pomoLeft, _pomoTotal;

    static void EnsureTick()
    {
        if (_tick == null)
        {
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _tick.Tick += (_, _) => Update();
        }
        if (TimerActive || WatchActive || PomoActive) _tick.Start(); else _tick.Stop();
    }

    // ---------------------------------------------------------------- temporizador
    public static void StartTimer(TimeSpan t)
    {
        _timerTotal = t;
        _timerLeft = t;
        _timerEnd = DateTime.Now + t;
        _timerPaused = false;
        IslandHub.Set(TimerActivity());
        EnsureTick();
    }

    public static void ToggleTimer()
    {
        if (!TimerActive) return;
        if (_timerPaused) { _timerEnd = DateTime.Now + _timerLeft; _timerPaused = false; }
        else { _timerLeft = _timerEnd - DateTime.Now; _timerPaused = true; }
        IslandHub.Set(TimerActivity());
    }

    public static void CancelTimer() { IslandHub.End(TimerId); EnsureTick(); }

    static Activity TimerActivity()
    {
        var left = _timerPaused ? _timerLeft : _timerEnd - DateTime.Now;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        return new Activity
        {
            Id = TimerId, Kind = ActivityKind.Timer, Glyph = "\uE916", Title = _timerPaused ? "Temporizador en pausa" : "Temporizador",
            Detail = $"de {Format(_timerTotal)}", Short = Format(left),
            Progress = _timerTotal.TotalSeconds > 0 ? 1 - left.TotalSeconds / _timerTotal.TotalSeconds : 0, Ring = true,
            Tint = Color.FromRgb(0xFF, 0x9F, 0x0A),
            Actions = { (_timerPaused ? "\uE768" : "\uE769", _timerPaused ? "Reanudar" : "Pausar", ToggleTimer), ("\uE711", "Cancelar", CancelTimer) },
        };
    }

    // ---------------------------------------------------------------- Pomodoro
    public static void StartPomodoro()
    {
        _pomoRound = 1;
        StartPhase(brk: false);
        EnsureTick();
    }

    static void StartPhase(bool brk)
    {
        _pomoBreak = brk;
        _pomoTotal = !brk ? PomoWork : _pomoRound >= PomoRounds ? PomoLong : PomoBreak;
        _pomoLeft = _pomoTotal;
        _pomoEnd = DateTime.Now + _pomoTotal;
        _pomoPaused = false;
        IslandHub.Set(PomoActivity());
    }

    public static void TogglePomodoro()
    {
        if (!PomoActive) return;
        if (_pomoPaused) { _pomoEnd = DateTime.Now + _pomoLeft; _pomoPaused = false; }
        else { _pomoLeft = _pomoEnd - DateTime.Now; _pomoPaused = true; }
        IslandHub.Set(PomoActivity());
    }

    /// <summary>Pasa a la fase siguiente (enfoque → descanso → enfoque…); tras el descanso largo, termina.</summary>
    public static void NextPhase(bool announce = false)
    {
        if (!PomoActive) return;
        if (_pomoBreak && _pomoRound >= PomoRounds)
        {
            StopPomodoro();
            if (announce) Finished("Pomodoro terminado", $"{PomoRounds} bloques de enfoque completados", "\uE73E", Color.FromRgb(0x30, 0xD1, 0x58));
            return;
        }
        if (_pomoBreak) { _pomoRound++; StartPhase(brk: false); if (announce) Finished("Vuelta al enfoque", $"Bloque {_pomoRound} de {PomoRounds} · {Format(PomoWork)}", "\uE7C1", Color.FromRgb(0xFF, 0x45, 0x3A)); }
        else { StartPhase(brk: true); if (announce) Finished(_pomoRound >= PomoRounds ? "Descanso largo" : "Hora del descanso", $"{Format(_pomoTotal)} · bloque {_pomoRound} de {PomoRounds} hecho", "\uEC32", Color.FromRgb(0x30, 0xD1, 0x58)); }
    }

    public static void StopPomodoro() { IslandHub.End(PomoId); EnsureTick(); }

    static void Finished(string title, string detail, string glyph, Color tint)
    {
        System.Media.SystemSounds.Asterisk.Play();
        IslandHub.Post(new Activity { Kind = ActivityKind.Alert, Glyph = glyph, Title = title, Detail = detail, Tint = tint, Duration = TimeSpan.FromSeconds(6) });
    }

    static Activity PomoActivity()
    {
        var left = _pomoPaused ? _pomoLeft : _pomoEnd - DateTime.Now;
        if (left < TimeSpan.Zero) left = TimeSpan.Zero;
        string phase = _pomoBreak ? (_pomoRound >= PomoRounds ? "Descanso largo" : "Descanso") : "Enfoque";
        return new Activity
        {
            Id = PomoId, Kind = ActivityKind.Timer, Glyph = _pomoBreak ? "\uEC32" : "\uE7C1",
            Title = _pomoPaused ? $"{phase} en pausa" : phase, Detail = $"Pomodoro · bloque {_pomoRound} de {PomoRounds}", Short = Format(left),
            Progress = _pomoTotal.TotalSeconds > 0 ? 1 - left.TotalSeconds / _pomoTotal.TotalSeconds : 0, Ring = true,
            Tint = _pomoBreak ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0x45, 0x3A),
            Actions =
            {
                (_pomoPaused ? "\uE768" : "\uE769", _pomoPaused ? "Reanudar" : "Pausar", TogglePomodoro),
                ("\uE893", _pomoBreak ? "Saltar el descanso" : "Pasar al descanso", () => NextPhase()),
                ("\uE71A", "Detener", StopPomodoro),
            },
        };
    }

    // ---------------------------------------------------------------- cronómetro
    public static void StartWatch()
    {
        _watchAcc = TimeSpan.Zero;
        _watchStart = DateTime.Now;
        _watchRunning = true;
        IslandHub.Set(WatchActivity());
        EnsureTick();
    }

    public static void ToggleWatch()
    {
        if (!WatchActive) return;
        if (_watchRunning) { _watchAcc += DateTime.Now - _watchStart; _watchRunning = false; }
        else { _watchStart = DateTime.Now; _watchRunning = true; }
        IslandHub.Set(WatchActivity());
    }

    public static void StopWatch() { IslandHub.End(WatchId); EnsureTick(); }

    static Activity WatchActivity()
    {
        var t = _watchAcc + (_watchRunning ? DateTime.Now - _watchStart : TimeSpan.Zero);
        return new Activity
        {
            Id = WatchId, Kind = ActivityKind.Stopwatch, Glyph = "\uE916", Title = _watchRunning ? "Cronómetro" : "Cronómetro detenido",
            Detail = "", Short = Format(t), Tint = Color.FromRgb(0x30, 0xD1, 0x58),
            Actions = { (_watchRunning ? "\uE769" : "\uE768", _watchRunning ? "Detener" : "Seguir", ToggleWatch), ("\uE711", "Quitar", StopWatch) },
        };
    }

    static void Update()
    {
        if (TimerActive)
        {
            if (!_timerPaused && DateTime.Now >= _timerEnd)
            {
                IslandHub.End(TimerId);
                System.Media.SystemSounds.Exclamation.Play();
                IslandHub.Post(new Activity
                {
                    Kind = ActivityKind.Alert, Glyph = "\uE916", Title = "Temporizador terminado", Detail = Format(_timerTotal),
                    Tint = Color.FromRgb(0xFF, 0x9F, 0x0A), Duration = TimeSpan.FromSeconds(10),
                    Actions = { ("\uE72C", "Repetir", () => StartTimer(_timerTotal)) },
                });
            }
            else if (!_timerPaused) IslandHub.Set(TimerActivity());
        }
        if (WatchActive && _watchRunning) IslandHub.Set(WatchActivity());
        if (PomoActive && !_pomoPaused)
        {
            if (DateTime.Now >= _pomoEnd) NextPhase(announce: true);
            else IslandHub.Set(PomoActivity());
        }
        EnsureTick();
    }

    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
