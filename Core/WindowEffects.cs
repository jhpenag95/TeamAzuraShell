using System.Diagnostics;
using System.IO;

namespace AzuraShell.Core;

/// <summary>
/// Aplica transparencia y fondos de vidrio (Mica / Acrylic) a las ventanas de otras aplicaciones.
/// Funciona por eventos de Windows (sin sondeo), así que no consume CPU mientras no se abran o activen ventanas.
/// </summary>
internal sealed class WindowEffects : IDisposable
{
    sealed class Tracked
    {
        public bool AddedLayered;   // nosotros activamos WS_EX_LAYERED (hay que quitarlo al restaurar)
        public byte Alpha = 255;
        public int Backdrop = -1;
        public uint Caption = Native.DWM_COLOR_DEFAULT, Border = Native.DWM_COLOR_DEFAULT, Text = Native.DWM_COLOR_DEFAULT;
        public bool Extended;
        public int Dark = -1;
    }

    static readonly HashSet<string> ExcludedClasses = new(StringComparer.Ordinal)
    {
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW", "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow",
        "MultitaskingViewFrame", "ForegroundStaging", "#32768",
    };

    static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "AzuraShell", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "LockApp", "TextInputHost",
    };

    readonly Dictionary<IntPtr, Tracked> _tracked = new();
    readonly Dictionary<uint, string> _procNames = new();
    readonly Native.WinEventProc _proc;  // referencia viva para que el GC no la libere
    IntPtr _hookShow, _hookFg, _hookDestroy;
    IntPtr _lastFg;
    Settings _s;

    public WindowEffects(Settings s)
    {
        _s = s;
        _proc = OnEvent;
    }

    public bool Running => _hookShow != IntPtr.Zero;

    public void Start()
    {
        if (Running) return;
        uint f = Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS;
        _hookShow = Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_SHOW, IntPtr.Zero, _proc, 0, 0, f);
        _hookFg = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, f);
        _hookDestroy = Native.SetWinEventHook(Native.EVENT_OBJECT_DESTROY, Native.EVENT_OBJECT_DESTROY, IntPtr.Zero, _proc, 0, 0, f);
        _lastFg = Native.GetForegroundWindow();
        ApplyToAll();
    }

    public void Stop()
    {
        foreach (var h in new[] { _hookShow, _hookFg, _hookDestroy })
            if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
        _hookShow = _hookFg = _hookDestroy = IntPtr.Zero;
        RestoreAll();
    }

    /// <summary>Volver a aplicar tras un cambio de configuración.</summary>
    /// <summary>¿Hace falta el motor? (efectos de ventana o color de énfasis en las ventanas).</summary>
    public static bool Needed(Settings s) => s.WindowEffects || s.TitleAccentStyle != TitleAccent.Neutro;

    /// <summary>
    /// Colores en formato COLORREF (0x00BBGGRR). Se mezcla el énfasis con un tono base del modo para
    /// que el resultado sea elegante (nunca el color puro y saturado que pinta Windows).
    /// </summary>
    /// <summary>0xRRGGBB → COLORREF (0x00BBGGRR) de DWM.</summary>
    static uint Rgb(uint rgb) => ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);

    /// <summary>Colores del marco: estilo de ventanas (Glass / Mac) y, encima, el énfasis de la ventana activa.</summary>
    static (uint caption, uint border, uint text) FrameColors(Settings s, bool active)
    {
        uint def = Native.DWM_COLOR_DEFAULT, cap = def, bor = def, txt = def;
        bool dark = s.IsDarkNow();
        if (s.WindowEffects)
        {
            switch (s.WindowLook)
            {
                case WindowLook.Glass:
                    // barra de título de vidrio (sin color propio) con un filo de luz, como cristal
                    bor = Rgb(active ? (dark ? 0x8A98B8u : 0xFFFFFFu) : (dark ? 0x3E4860u : 0xDCE2EEu));
                    if (!active) txt = Rgb(dark ? 0x8C96ABu : 0x7A8396u);
                    break;
                case WindowLook.Mac:
                    // barra unificada grafito, borde fino y títulos atenuados en segundo plano
                    cap = Rgb(dark ? 0x1F2433u : 0xECEDF1u);
                    bor = Rgb(dark ? 0x323A4Du : 0xC6CAD3u);
                    txt = Rgb(active ? (dark ? 0xE8EBF2u : 0x1E2230u) : (dark ? 0x6C7486u : 0xA0A6B2u));
                    break;
            }
        }
        if (s.TitleAccentStyle == TitleAccent.Neutro || !active) return (cap, bor, txt);
        // énfasis: solo la ventana activa lleva color
        var a = ThemeService.ParseColor(s.Accent);
        var baseC = dark ? System.Windows.Media.Color.FromRgb(0x1C, 0x22, 0x31) : System.Windows.Media.Color.FromRgb(0xF3, 0xF5, 0xF9);
        uint Mix(double k)
        {
            byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * k);
            return (uint)(M(baseC.R, a.R) | (M(baseC.G, a.G) << 8) | (M(baseC.B, a.B) << 16));
        }
        bor = Mix(1.0);
        // barra tintada solo sin estilo propio: con Glass o Mac manda la barra del estilo
        bool styled = s.WindowEffects && s.WindowLook != WindowLook.Personalizado;
        if (s.TitleAccentStyle == TitleAccent.Tinte && !styled) cap = Mix(dark ? 0.34 : 0.24);
        return (cap, bor, txt);
    }

    public void Refresh(Settings s)
    {
        _s = s;
        if (!Needed(s)) { Stop(); return; }
        if (!Running) { Start(); return; }
        ApplyToAll();
    }

    public void Dispose() => Stop();

    // ---------------------------------------------------------------- eventos
    void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
        try
        {
            switch (ev)
            {
                case Native.EVENT_OBJECT_DESTROY:
                    _tracked.Remove(hwnd);
                    break;
                case Native.EVENT_OBJECT_SHOW:
                    if (Native.GetAncestor(hwnd, Native.GA_ROOT) == hwnd) Apply(hwnd, hwnd == Native.GetForegroundWindow());
                    break;
                case Native.EVENT_SYSTEM_FOREGROUND:
                    var prev = _lastFg;
                    _lastFg = hwnd;
                    if (prev != IntPtr.Zero && prev != hwnd && Native.IsWindow(prev)) Apply(prev, false);
                    Apply(hwnd, true);
                    break;
            }
        }
        catch { /* una ventana que desaparece a mitad de camino no debe tumbar la app */ }
    }

    // ---------------------------------------------------------------- lógica
    public void ApplyToAll()
    {
        var fg = Native.GetForegroundWindow();
        var list = new List<IntPtr>();
        Native.EnumWindows((h, _) => { list.Add(h); return true; }, IntPtr.Zero);
        foreach (var h in list) Apply(h, h == fg);
        foreach (var dead in _tracked.Keys.Where(h => !Native.IsWindow(h)).ToList()) _tracked.Remove(dead);
    }

    string ProcessName(IntPtr h)
    {
        Native.GetWindowThreadProcessId(h, out uint pid);
        if (_procNames.TryGetValue(pid, out var n)) return n;
        var path = Native.ProcessPath(pid);
        n = path != null ? Path.GetFileNameWithoutExtension(path) : "";
        if (_procNames.Count > 400) _procNames.Clear();
        _procNames[pid] = n;
        return n;
    }

    bool Eligible(IntPtr h, out string proc)
    {
        proc = "";
        if (!Native.IsWindowVisible(h) || Native.IsCloaked(h)) return false;
        long st = Native.Style(h), ex = Native.ExStyle(h);
        if ((st & Native.WS_CAPTION) != Native.WS_CAPTION || (st & Native.WS_CHILD) != 0) return false;
        if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return false;
        if (ExcludedClasses.Contains(Native.ClassName(h))) return false;
        proc = ProcessName(h);
        return proc.Length > 0 && !ExcludedProcesses.Contains(proc);
    }

    AppRule? RuleFor(string proc) => _s.Rules.FirstOrDefault(r => string.Equals(r.Process, proc, StringComparison.OrdinalIgnoreCase));

    void Apply(IntPtr h, bool active)
    {
        if (!Eligible(h, out var proc)) return;
        var rule = RuleFor(proc);
        if (rule?.Excluded == true) { Restore(h); return; }

        _tracked.TryGetValue(h, out var t);
        bool isNew = t == null;
        t ??= new Tracked();

        // 0) color de énfasis en la ventana (borde fino y/o tinte suave en la barra de título)
        var (cap, bor, txt) = FrameColors(_s, active);
        if (t.Caption != cap) { Native.SetDwmColor(h, Native.DWMWA_CAPTION_COLOR, cap); t.Caption = cap; }
        if (t.Border != bor) { Native.SetDwmColor(h, Native.DWMWA_BORDER_COLOR, bor); t.Border = bor; }
        if (t.Text != txt) { Native.SetDwmColor(h, Native.DWMWA_TEXT_COLOR, txt); t.Text = txt; }

        if (!_s.WindowEffects)
        {
            // el motor corre solo por el color de énfasis: el resto queda como lo trae cada app
            SetAlpha(h, t, 255);
            if (t.Backdrop > 0) { Native.SetDwm(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, 0); t.Backdrop = 0; }
            if (t.Extended) { var m0 = new Native.MARGINS(0); Native.DwmExtendFrameIntoClientArea(h, ref m0); t.Extended = false; }
            _tracked[h] = t;
            return;
        }

        // 1) barra de título clara/oscura según el modo
        if (_s.TitleBarsFollowMode)
        {
            int dark = _s.IsDarkNow() ? 1 : 0;
            if (t.Dark != dark) { Native.SetDwm(h, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, dark); t.Dark = dark; }
        }

        // 2) esquinas redondeadas
        if (_s.RoundCorners && isNew) Native.SetDwm(h, Native.DWMWA_WINDOW_CORNER_PREFERENCE, 2);

        // 3) fondo de vidrio (Mica / Acrylic)
        // "Ninguno" = 0 (automático): devuelve a cada app su fondo original en vez de quitarle el suyo
        int bd = _s.Backdrop == Backdrop.Ninguno ? 0 : (int)_s.Backdrop;
        if (t.Backdrop != bd) { Native.SetDwm(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, bd); t.Backdrop = bd; }
        bool extend = _s.GlassWholeWindow && _s.Backdrop != Backdrop.Ninguno;
        if (t.Extended != extend)
        {
            var m = new Native.MARGINS(extend ? -1 : 0);
            Native.DwmExtendFrameIntoClientArea(h, ref m);
            t.Extended = extend;
        }

        // 4) opacidad (ventana activa / inactiva, o la regla de la app)
        int pct = rule != null ? rule.Opacity : (active ? _s.ActiveOpacity : _s.InactiveOpacity);
        if (rule != null && !active) pct = Math.Min(pct, _s.InactiveOpacity);
        // maximizada: queda sólida aunque no tenga el foco; si no, a través de ella se verían el escritorio y los
        // widgets (sobre un fondo oscuro parecen estar encima)
        if (!active && rule == null && Native.IsZoomed(h)) pct = 100;
        byte alpha = (byte)Math.Clamp(pct * 255 / 100, 40, 255);
        SetAlpha(h, t, alpha);

        _tracked[h] = t;
    }

    static void SetAlphaRaw(IntPtr h, byte a) => Native.SetLayeredWindowAttributes(h, 0, a, Native.LWA_ALPHA);

    void SetAlpha(IntPtr h, Tracked t, byte alpha)
    {
        if (t.Alpha == alpha) return;
        long ex = Native.ExStyle(h);
        bool layered = (ex & Native.WS_EX_LAYERED) != 0;
        if (alpha < 255)
        {
            if (!layered)
            {
                Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_LAYERED));
                t.AddedLayered = true;
            }
            else if (!t.AddedLayered)
            {
                // la app ya usa su propia transparencia por píxel: no tocarla, se rompería su dibujo
                if (!Native.GetLayeredWindowAttributes(h, out _, out _, out int fl) || (fl & Native.LWA_ALPHA) == 0) return;
            }
            SetAlphaRaw(h, alpha);
        }
        else if (t.AddedLayered)
        {
            SetAlphaRaw(h, 255);
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)(Native.ExStyle(h) & ~Native.WS_EX_LAYERED));
            t.AddedLayered = false;
        }
        t.Alpha = alpha;
    }

    void Restore(IntPtr h)
    {
        if (!_tracked.TryGetValue(h, out var t)) return;
        try
        {
            if (Native.IsWindow(h))
            {
                SetAlpha(h, t, 255);
                if (t.Backdrop >= 0) Native.SetDwm(h, Native.DWMWA_SYSTEMBACKDROP_TYPE, 0);
                if (t.Caption != Native.DWM_COLOR_DEFAULT) Native.SetDwmColor(h, Native.DWMWA_CAPTION_COLOR, Native.DWM_COLOR_DEFAULT);
                if (t.Border != Native.DWM_COLOR_DEFAULT) Native.SetDwmColor(h, Native.DWMWA_BORDER_COLOR, Native.DWM_COLOR_DEFAULT);
                if (t.Text != Native.DWM_COLOR_DEFAULT) Native.SetDwmColor(h, Native.DWMWA_TEXT_COLOR, Native.DWM_COLOR_DEFAULT);
                if (t.Extended) { var m = new Native.MARGINS(0); Native.DwmExtendFrameIntoClientArea(h, ref m); }
            }
        }
        catch { }
        _tracked.Remove(h);
    }

    public void RestoreAll()
    {
        foreach (var h in _tracked.Keys.ToList()) Restore(h);
        _tracked.Clear();
    }

    /// <summary>
    /// Emergencia (--restaurar): vuelve opacas todas las ventanas con transparencia uniforme,
    /// aunque Azura Shell se haya cerrado de golpe y no recuerde cuáles modificó.
    /// </summary>
    public static void RestoreEverything()
    {
        Native.EnumWindows((h, lp) =>
        {
            try
            {
                long ex = Native.ExStyle(h);
                if ((ex & Native.WS_EX_LAYERED) != 0 && (Native.Style(h) & Native.WS_CAPTION) == Native.WS_CAPTION &&
                    Native.GetLayeredWindowAttributes(h, out _, out byte a, out int fl) && (fl & Native.LWA_ALPHA) != 0 && a < 255)
                {
                    SetAlphaRaw(h, 255);
                    Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, (IntPtr)(ex & ~Native.WS_EX_LAYERED));
                }
            }
            catch { }
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>Procesos con ventanas visibles, para el selector de reglas por app.</summary>
    public List<string> OpenAppNames()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        Native.EnumWindows((h, _) => { if (Eligible(h, out var p)) names.Add(p); return true; }, IntPtr.Zero);
        return names.ToList();
    }

    public int TrackedCount => _tracked.Count;
}
