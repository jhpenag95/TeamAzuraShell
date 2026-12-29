using System.Numerics;
using System.Runtime.InteropServices;
using global::Windows.UI.Composition;
using global::Windows.UI.Composition.Desktop;
using WinRT;

namespace AzuraShell.Core;

/// <summary>
/// Desenfoque de lo que hay detrás de una ventana, con la forma que se quiera y bordes suavizados, usando la capa
/// de composición de Windows (pincel «host backdrop» en un visual bajo el contenido WPF).
/// Sustituye al desenfoque por política de acento (SetWindowCompositionAttribute), que en Windows 11 ignora la
/// región de la ventana y oscurece sus bordes: se veía como una sombra tenue alrededor del Dock.
/// Si algo falla (Windows antiguo, transparencias apagadas), <see cref="TryCreate"/> devuelve null y se usa el método anterior.
/// </summary>
internal sealed class BackdropBlur : IDisposable
{
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICompositorDesktopInterop
    {
        void CreateDesktopWindowTarget(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool isTopmost, out IntPtr target);
        void EnsureOnThread(uint threadId);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DispatcherQueueOptions { public int dwSize, threadType, apartmentType; }
    [DllImport("CoreMessaging.dll")] static extern int CreateDispatcherQueueController(DispatcherQueueOptions o, out IntPtr controller);

    static IntPtr _queue;          // una cola por proceso (hilo de la interfaz), vive mientras Azura
    static Compositor? _compositor;

    readonly DesktopWindowTarget _target;
    readonly SpriteVisual _sprite;
    readonly CompositionRoundedRectangleGeometry _shape;

    BackdropBlur(IntPtr hwnd)
    {
        var c = Compositor();
        var interop = (ICompositorDesktopInterop)Marshal.GetObjectForIUnknown(((IWinRTObject)c).NativeObject.ThisPtr);
        interop.CreateDesktopWindowTarget(hwnd, false /* debajo del contenido WPF */, out var raw);
        _target = DesktopWindowTarget.FromAbi(raw);
        Marshal.Release(raw);
        _shape = c.CreateRoundedRectangleGeometry();
        _sprite = c.CreateSpriteVisual();
        _sprite.Brush = c.CreateHostBackdropBrush();
        _sprite.Clip = c.CreateGeometricClip(_shape);
        _target.Root = _sprite;
    }

    static Compositor Compositor()
    {
        if (_compositor != null) return _compositor;
        if (_queue == IntPtr.Zero)
        {
            // DQTYPE_THREAD_CURRENT (2), DQTAT_COM_STA (2): el hilo de WPF ya es STA
            int hr = CreateDispatcherQueueController(new DispatcherQueueOptions { dwSize = Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2, apartmentType = 2 }, out _queue);
            Marshal.ThrowExceptionForHR(hr);
        }
        return _compositor = new Compositor();
    }

    /// <summary>Crea el desenfoque para la ventana (null si este Windows no lo permite).</summary>
    public static BackdropBlur? TryCreate(IntPtr hwnd)
    {
        try
        {
            Native.SetDwm(hwnd, 17 /* DWMWA_USE_HOSTBACKDROPBRUSH */, 1);
            return new BackdropBlur(hwnd);
        }
        catch (Exception ex) { App.Log(ex); return null; }
    }

    /// <summary>Tamaño de la zona desenfocada (píxeles físicos), con un margen interior y radio de esquina.</summary>
    public void Shape(int w, int h, float inset, float radius)
    {
        _sprite.Size = new Vector2(w, h);
        _shape.Offset = new Vector2(inset, inset);
        _shape.Size = new Vector2(Math.Max(0, w - inset * 2), Math.Max(0, h - inset * 2));
        _shape.CornerRadius = new Vector2(radius, radius);
    }

    /// <summary>
    /// Zona desenfocada en cualquier lugar de la ventana (píxeles físicos): el visual cubre la ventana y el recorte
    /// redondeado va en (x, y) con ese tamaño y radio. Con ancho o alto cero no se ve nada.
    /// </summary>
    public void Place(int winW, int winH, float x, float y, float w, float h, float radius)
    {
        _sprite.Size = new Vector2(winW, winH);
        _shape.Offset = new Vector2(x, y);
        _shape.Size = new Vector2(Math.Max(0, w), Math.Max(0, h));
        _shape.CornerRadius = new Vector2(radius, radius);
    }

    public void Dispose()
    {
        try { _target.Root = null; _sprite.Dispose(); _shape.Dispose(); _target.Dispose(); } catch { }
    }
}
