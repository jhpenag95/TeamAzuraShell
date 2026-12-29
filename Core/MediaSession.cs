using System.IO;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace AzuraShell.Core;

/// <summary>Lo que suena ahora (cualquier app que comparta su reproducción con Windows: Spotify, navegadores, etc.).</summary>
internal sealed record NowPlaying(string Title, string Artist, bool Playing, BitmapImage? Cover, string App)
{
    /// <summary>Controles que la app admite de verdad (los demás se muestran desactivados, nunca simulados).</summary>
    public bool CanPrev { get; init; } = true;
    public bool CanNext { get; init; } = true;
    public bool CanPlayPause { get; init; } = true;
    /// <summary>La app deja mover la posición (barra de progreso arrastrable).</summary>
    public bool CanSeek { get; init; }
    /// <summary>Duración (cero = la app no publica la línea de tiempo: sin barra).</summary>
    public TimeSpan Length { get; init; }
    /// <summary>Posición publicada por la app y cuándo la publicó (se interpola mientras suena).</summary>
    public TimeSpan Position { get; init; }
    public DateTimeOffset PositionAt { get; init; }
    public double Rate { get; init; } = 1;

    public bool HasTimeline => Length.TotalSeconds >= 1;

    /// <summary>Posición estimada ahora (las apps solo avisan al cambiar de estado o al saltar).</summary>
    public TimeSpan Now
    {
        get
        {
            var p = Position;
            if (Playing && PositionAt != default) p += TimeSpan.FromTicks((long)((DateTimeOffset.Now - PositionAt).Ticks * Rate));
            return p < TimeSpan.Zero ? TimeSpan.Zero : HasTimeline && p > Length ? Length : p;
        }
    }
}

/// <summary>
/// Sesión multimedia de Windows (la misma que usa el control de volumen del sistema). Avisa con <see cref="Changed"/>
/// en el hilo de la interfaz; sin música no hace nada. Solo existe mientras alguien la usa (la isla).
/// </summary>
internal static class MediaSession
{
    static GlobalSystemMediaTransportControlsSessionManager? _mgr;
    static GlobalSystemMediaTransportControlsSession? _session;
    static System.Windows.Threading.Dispatcher? _ui;
    static int _users;
    static int _version;

    public static NowPlaying? Current { get; private set; }
    public static event Action? Changed;

    public static async void Start()
    {
        if (_users++ > 0) return;
        _ui = System.Windows.Application.Current.Dispatcher;
        try
        {
            _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _mgr.CurrentSessionChanged += (_, _) => Attach();
            Attach();
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public static void Stop()
    {
        if (--_users > 0) return;
        _users = 0;
        Detach();
        _mgr = null;
        Current = null;
    }

    static void Attach()
    {
        Detach();
        _session = _mgr?.GetCurrentSession();
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnChanged;
            _session.PlaybackInfoChanged += OnChanged;
            _session.TimelinePropertiesChanged += OnChanged;
        }
        Refresh();
    }

    static void Detach()
    {
        if (_session == null) return;
        _session.MediaPropertiesChanged -= OnChanged;
        _session.PlaybackInfoChanged -= OnChanged;
        _session.TimelinePropertiesChanged -= OnChanged;
        _session = null;
    }

    static void OnChanged(GlobalSystemMediaTransportControlsSession s, object e) => Refresh();

    /// <summary>Lee título, artista, estado y carátula (la carátula se decodifica pequeña, 96 px).</summary>
    static int _retries;

    static async void Refresh()
    {
        int v = ++_version;
        var s = _session;
        NowPlaying? np = null;
        try
        {
            if (s != null)
            {
                var props = await s.TryGetMediaPropertiesAsync();
                var info = s.GetPlaybackInfo();
                bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                byte[]? cover = null;
                var prev = Current;
                bool sameTrack = prev != null && props != null && prev.Title == props.Title && prev.Artist == (props.Artist ?? "") && prev.Cover != null;
                if (props?.Thumbnail != null && !sameTrack)
                {
                    using var stream = await props.Thumbnail.OpenReadAsync();
                    using var net = stream.AsStreamForRead();
                    using var ms = new MemoryStream();
                    await net.CopyToAsync(ms);
                    cover = ms.ToArray();
                }
                if (props != null && !string.IsNullOrWhiteSpace(props.Title))
                {
                    var c = info?.Controls;
                    np = new NowPlaying(props.Title, props.Artist ?? "", playing, null, s.SourceAppUserModelId ?? "")
                    {
                        CanPrev = c?.IsPreviousEnabled ?? false,
                        CanNext = c?.IsNextEnabled ?? false,
                        CanPlayPause = c == null || c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled,
                        Rate = info?.PlaybackRate is double r && r > 0 ? r : 1,
                    };
                    try
                    {
                        var tl = s.GetTimelineProperties();
                        var len = tl.EndTime - tl.StartTime;
                        if (len.TotalSeconds >= 1 && len.TotalHours < 24)
                            np = np with
                            {
                                Length = len, Position = tl.Position - tl.StartTime, PositionAt = tl.LastUpdatedTime,
                                CanSeek = (c?.IsPlaybackPositionEnabled ?? false) && tl.MaxSeekTime > tl.MinSeekTime,
                            };
                    }
                    catch { } // sin línea de tiempo: sin barra
                }
                if (np != null && sameTrack) np = np with { Cover = prev!.Cover };
                else if (np != null && cover != null)
                    np = np with { Cover = await (_ui ?? System.Windows.Application.Current.Dispatcher).InvokeAsync(() => Decode(cover)) };
            }
        }
        catch (System.Runtime.InteropServices.COMException ex) when (ex.HResult == unchecked((int)0x80070015))
        {
            // la app acaba de registrarse y Windows aún no tiene sus datos: se vuelve a leer en un momento
            if (_retries++ < 4) { await Task.Delay(500); if (v == _version) Refresh(); }
            return;
        }
        catch (Exception ex) { App.Log(ex); }
        _retries = 0;
        if (v != _version) return; // llegó un cambio más nuevo mientras se leía
        _ui?.BeginInvoke(() =>
        {
            Current = np;
            Changed?.Invoke();
        });
    }

    static BitmapImage? Decode(byte[] data)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 96;
            bmp.StreamSource = new MemoryStream(data);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public static async void PlayPause() { try { if (_session != null) await _session.TryTogglePlayPauseAsync(); } catch { } }
    public static async void Next() { try { if (_session != null) await _session.TrySkipNextAsync(); } catch { } }
    public static async void Previous() { try { if (_session != null) await _session.TrySkipPreviousAsync(); } catch { } }

    /// <summary>Lleva la reproducción a esa posición (solo si la app lo admite: <see cref="NowPlaying.CanSeek"/>).</summary>
    public static async void Seek(TimeSpan to)
    {
        try
        {
            if (_session == null || Current is not { CanSeek: true }) return;
            var start = _session.GetTimelineProperties().StartTime;
            await _session.TryChangePlaybackPositionAsync((start + to).Ticks);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>Trae al frente la app que reproduce (su ventana si ya está abierta; si no, la abre por su id de app).</summary>
    public static void OpenApp()
    {
        var id = Current?.App;
        if (string.IsNullOrEmpty(id)) return;
        try
        {
            // id de una app de escritorio ("Spotify.exe", "chrome"…) o de paquete ("Empresa.App_xxxx!App")
            string exe = System.IO.Path.GetFileNameWithoutExtension(id.Split('!')[0]);
            string pkg = id.Contains('!') ? id.Split('!')[0].Split('_')[0] : "";
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        bool match = p.ProcessName.Equals(exe, StringComparison.OrdinalIgnoreCase) ||
                                     (exe.Length > 3 && p.ProcessName.Contains(exe, StringComparison.OrdinalIgnoreCase)) ||
                                     (pkg.Length > 3 && pkg.EndsWith("." + p.ProcessName, StringComparison.OrdinalIgnoreCase));
                        if (match) { Shell.Activate(p.MainWindowHandle); return; }
                    }
                    catch { }
                }
            }
            if (id.Contains('!'))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + id) { UseShellExecute = true });
        }
        catch (Exception ex) { App.Log(ex); }
    }
}
