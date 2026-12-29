using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace AzuraShell.Core;

/// <summary>
/// Fondo de escritorio en tres modos: imagen fija, presentación (rota cada X minutos) o video.
/// El video corre en un proceso aparte (AzuraShell.exe --video) para que la app principal siga liviana
/// y para que, si el video falla, no afecte al resto.
/// </summary>
internal sealed class WallpaperService : IDisposable
{
    readonly DispatcherTimer _slideTimer = new();
    readonly Random _rng = new();
    Settings _s;
    Process? _video;
    string? _videoRunningPath;
    int _slideIndex = -1;
    List<string> _order = new();

    public WallpaperService(Settings s)
    {
        _s = s;
        _slideTimer.Tick += (_, _) => NextSlide();
    }

    public string? CurrentSlide { get; private set; }
    public bool VideoRunning => _video is { HasExited: false };

    /// <summary>Aplica el modo configurado. Llamar al iniciar, al cambiar ajustes o al cambiar claro/oscuro.</summary>
    public void Apply(Settings s, bool dark, bool modeChanged = false)
    {
        _s = s;
        FixMissing(dark);
        switch (s.WallpaperKind)
        {
            case WallpaperKind.Imagen:
                StopSlides();
                StopVideo(restoreStatic: false);
                var wp = dark ? s.WallpaperDark : s.WallpaperLight;
                if (wp != null && (modeChanged || !SameAsCurrent(wp) || Assets.UpdatedWallpapers.Remove(wp))) ThemeService.SetWallpaper(wp);
                break;

            case WallpaperKind.Presentacion:
                StopVideo(restoreStatic: false);
                _slideTimer.Interval = TimeSpan.FromMinutes(Math.Max(1, s.SlideshowMinutes));
                bool rebuilt = RebuildOrder(dark);
                if (rebuilt || modeChanged || CurrentSlide == null) NextSlide();
                _slideTimer.Stop();
                _slideTimer.Start();
                break;

            case WallpaperKind.Video:
                StopSlides();
                if (s.VideoPath != null && File.Exists(s.VideoPath)) StartVideo(s.VideoPath);
                break;
        }
    }

    void FixMissing(bool dark)
    {
        if (_s.WallpaperDark == null || !File.Exists(_s.WallpaperDark)) _s.WallpaperDark = Assets.DefaultWallpaper(true);
        if (_s.WallpaperLight == null || !File.Exists(_s.WallpaperLight)) _s.WallpaperLight = Assets.DefaultWallpaper(false);
    }

    static bool SameAsCurrent(string path) =>
        string.Equals(path, ThemeService.CurrentWallpaper(), StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- presentación
    public List<string> SlideCandidates(bool dark)
    {
        IEnumerable<string> azura = Assets.AzuraWallpapers()
            .Where(f => f.EndsWith(dark ? "-Oscuro.jpg" : "-Claro.jpg", StringComparison.OrdinalIgnoreCase));
        return (_s.SlideshowSource switch
        {
            SlideSource.MisImagenes => Assets.UserImages(_s),
            SlideSource.Azura => azura,
            _ => Assets.UserImages(_s).Concat(azura),
        }).ToList();
    }

    bool RebuildOrder(bool dark)
    {
        var list = SlideCandidates(dark);
        if (list.Count == 0) list = Assets.AzuraWallpapers().ToList(); // sin imágenes propias: usar las de Azura
        var sorted = list.OrderBy(x => x).ToList();
        if (_order.Count == sorted.Count && _order.OrderBy(x => x).SequenceEqual(sorted)) return false;
        _order = _s.SlideshowShuffle ? sorted.OrderBy(_ => _rng.Next()).ToList() : sorted;
        _slideIndex = -1;
        return true;
    }

    public void NextSlide()
    {
        if (_order.Count == 0) return;
        _slideIndex = (_slideIndex + 1) % _order.Count;
        if (_slideIndex == 0 && _s.SlideshowShuffle && _order.Count > 2)
            _order = _order.OrderBy(_ => _rng.Next()).ToList();
        CurrentSlide = _order[_slideIndex];
        ThemeService.SetWallpaper(CurrentSlide);
    }

    void StopSlides()
    {
        _slideTimer.Stop();
        _order.Clear();
        CurrentSlide = null;
    }

    // ---------------------------------------------------------------- video
    void StartVideo(string path)
    {
        if (VideoRunning && _videoRunningPath == path) return;
        StopVideo(restoreStatic: false);
        var args = $"--video \"{path}\" --padre {Environment.ProcessId}" +
                   (_s.VideoPauseWhenCovered ? " --pausar-tapado" : "") +
                   (_s.VideoPauseOnBattery ? " --pausar-bateria" : "") +
                   (_s.VideoSound ? " --sonido" : "");
        _video = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
        _videoRunningPath = path;
    }

    /// <summary>Detiene el video. restoreStatic: vuelve a pintar la imagen fija para que no quede un cuadro congelado.</summary>
    public void StopVideo(bool restoreStatic)
    {
        if (_video != null)
        {
            try
            {
                if (!_video.HasExited)
                {
                    try { EventWaitHandle.OpenExisting(VideoWallpaper.ExitEventName).Set(); } catch { }
                    if (!_video.WaitForExit(1500)) _video.Kill();
                }
            }
            catch { }
            _video.Dispose();
            _video = null;
            _videoRunningPath = null;
            restoreStatic = true;
        }
        if (restoreStatic)
        {
            var wp = ThemeService.CurrentWallpaper();
            if (!string.IsNullOrEmpty(wp)) ThemeService.SetWallpaper(wp, force: true);
        }
    }

    /// <summary>Detiene la presentación y el fondo de video sin cambiar el fondo actual.</summary>
    public void Pause()
    {
        StopSlides();
        StopVideo(restoreStatic: false);
    }

    public void Dispose()
    {
        _slideTimer.Stop();
        StopVideo(restoreStatic: true);
    }
}
