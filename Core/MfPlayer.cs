using System.Runtime.InteropServices;

namespace AzuraShell.Core;

/// <summary>
/// Reproductor mínimo sobre MFPlay (Media Foundation, incluido en Windows): decodifica con la GPU y dibuja
/// directamente en una ventana. Mucho más liviano que un reproductor WPF.
/// </summary>
[ComVisible(true)]
internal sealed class MfPlayer : IMFPMediaPlayerCallback, IDisposable
{
    IMFPMediaPlayer? _p;
    readonly bool _loop;
    readonly int _w, _h;
    public event Action<string>? Failed;

    public MfPlayer(string path, IntPtr hwnd, int width, int height, bool muted, bool loop = true)
    {
        _loop = loop;
        _w = width;
        _h = height;
        int hr = MFPCreateMediaPlayer(path, true, 0, this, hwnd, out _p);
        if (hr < 0 || _p == null) throw new COMException("No se pudo abrir el video", hr);
        _p.SetMute(muted);
    }

    public void Play() => _p?.Play();
    public void Pause() => _p?.Pause();

    void IMFPMediaPlayerCallback.OnMediaPlayerEvent(IntPtr header)
    {
        var h = Marshal.PtrToStructure<MFP_EVENT_HEADER>(header);
        try
        {
            switch (h.eEventType)
            {
                case 6: // MEDIAITEM_SET: recortar para llenar la pantalla sin franjas negras
                    FillCrop();
                    break;
                case 11: // PLAYBACK_ENDED: volver al inicio (bucle)
                    if (_loop && _p != null)
                    {
                        var g = Guid.Empty;
                        var pos = new PropVariant { vt = 20 /* VT_I8 */ };
                        _p.SetPosition(ref g, ref pos);
                        _p.Play();
                    }
                    break;
                case 10: // ERROR
                    Failed?.Invoke($"Error de Media Foundation 0x{h.hrEvent:X8}");
                    break;
            }
        }
        catch (Exception ex) { Failed?.Invoke(ex.Message); }
    }

    void FillCrop()
    {
        if (_p == null) return;
        _p.GetNativeVideoSize(out var vid, out _);
        if (vid.cx <= 0 || vid.cy <= 0) return;
        double va = (double)vid.cx / vid.cy, sa = (double)_w / _h;
        var r = new MFVideoNormalizedRect { left = 0, top = 0, right = 1, bottom = 1 };
        if (va > sa) { float k = (float)(sa / va); r.left = (1 - k) / 2; r.right = r.left + k; }
        else if (va < sa) { float k = (float)(va / sa); r.top = (1 - k) / 2; r.bottom = r.top + k; }
        _p.SetVideoSourceRect(ref r);
        _p.SetAspectRatioMode(0); // MFVideoARMode_None: ya está recortado a la proporción de la pantalla
        _p.UpdateVideo();
    }

    public void Dispose()
    {
        try { _p?.Shutdown(); } catch { }
        if (_p != null) Marshal.ReleaseComObject(_p);
        _p = null;
    }

    // ---------------------------------------------------------------- interop
    [DllImport("mfplay.dll", CharSet = CharSet.Unicode)]
    static extern int MFPCreateMediaPlayer(string url, [MarshalAs(UnmanagedType.Bool)] bool startPlayback, int options,
        IMFPMediaPlayerCallback callback, IntPtr hwnd, out IMFPMediaPlayer player);

    [StructLayout(LayoutKind.Sequential)]
    struct MFP_EVENT_HEADER { public int eEventType; public int hrEvent; public IntPtr pMediaPlayer; public int eState; public IntPtr pPropertyStore; }
}

[StructLayout(LayoutKind.Sequential)] internal struct SIZE { public int cx, cy; }
[StructLayout(LayoutKind.Sequential)] internal struct MFVideoNormalizedRect { public float left, top, right, bottom; }
[StructLayout(LayoutKind.Explicit, Size = 24)] internal struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public long hVal; }

[ComImport, Guid("766C8FFB-5FDB-4fea-A28D-B912996F51BD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFPMediaPlayerCallback
{
    [PreserveSig] void OnMediaPlayerEvent(IntPtr eventHeader);
}

/// <summary>Orden exacto de la tabla de métodos de mfplay.h (los que no se usan solo reservan su lugar).</summary>
[ComImport, Guid("A714590A-58AF-430a-85BF-44F5EC838D85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFPMediaPlayer
{
    void Play();
    void Pause();
    void Stop();
    void FrameStep();
    void SetPosition(ref Guid positionType, ref PropVariant position);
    void _GetPosition();
    void _GetDuration();
    void _SetRate();
    void _GetRate();
    void _GetSupportedRates();
    void _GetState();
    void _CreateMediaItemFromURL();
    void _CreateMediaItemFromObject();
    void _SetMediaItem();
    void _ClearMediaItem();
    void _GetMediaItem();
    void _GetVolume();
    void _SetVolume();
    void _GetBalance();
    void _SetBalance();
    void _GetMute();
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute);
    void GetNativeVideoSize(out SIZE video, out SIZE aspect);
    void _GetIdealVideoSize();
    void SetVideoSourceRect(ref MFVideoNormalizedRect rect);
    void _GetVideoSourceRect();
    void SetAspectRatioMode(int mode);
    void _GetAspectRatioMode();
    void _GetVideoWindow();
    void UpdateVideo();
    void _SetBorderColor();
    void _GetBorderColor();
    void _InsertEffect();
    void _RemoveEffect();
    void _RemoveAllEffects();
    void Shutdown();
}
