using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Vista rápida estilo Finder: espacio en el Explorador abre la vista previa del archivo seleccionado
/// (imágenes, texto y código, PDF, video, audio; el resto con su miniatura y datos). No roba el foco:
/// el Explorador sigue respondiendo a las flechas, y la vista sigue a la selección.
/// </summary>
internal sealed class QuickLook : Window
{
    static QuickLook? _current;
    static QuickLookHook? _hook;
    static App? _app;

    public static void Start(App app)
    {
        _app = app;
        if (_hook != null) { _hook.Enabled = true; return; }
        _hook = new QuickLookHook((cmd, hwnd) => app.Dispatcher.BeginInvoke(() => Handle(cmd, hwnd)));
        _hook.Start();
    }

    public static void Stop()
    {
        if (_hook != null) _hook.Enabled = false;
        _current?.CloseSoft();
    }

    static void Handle(QuickLookHook.Cmd cmd, IntPtr explorer)
    {
        try
        {
            if (cmd == QuickLookHook.Cmd.Close) { _current?.CloseSoft(); return; }
            if (cmd == QuickLookHook.Cmd.Toggle && _current != null) { _current.CloseSoft(); return; }
            if (cmd == QuickLookHook.Cmd.Moved && _current == null) return;
            // al moverse con las flechas, el Explorador actualiza la selección un instante después
            if (cmd == QuickLookHook.Cmd.Moved)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
                t.Tick += (_, _) => { t.Stop(); Show(explorer, true); };
                t.Start();
                return;
            }
            Show(explorer, false);
        }
        catch (Exception ex) { App.Log(ex); }
    }

    static void Show(IntPtr explorer, bool follow)
    {
        var sel = ExplorerSelection.Get(explorer);
        if (sel.Count == 0) { if (!follow) _current?.CloseSoft(); return; }
        string path = sel[0];
        if (_current != null)
        {
            if (string.Equals(_current._path, path, StringComparison.OrdinalIgnoreCase)) return;
            _current.Load(path, explorer);
            return;
        }
        _current = new QuickLook(path, explorer);
        _current.Show();
    }

    /// <summary>Pruebas: abre la vista rápida de un archivo sin pasar por el Explorador.</summary>
    public static void TestOpen(string path)
    {
        if (_current != null) { _current.Load(path, IntPtr.Zero); return; }
        _current = new QuickLook(path, IntPtr.Zero);
        _current._watch.Stop();
        _current.Show();
    }

    public static void TestClose() => _current?.CloseSoft();

    public static void TestCapture(string file)
    {
        if (_current?.Content is not FrameworkElement fe) return;
        var rtb = new RenderTargetBitmap((int)_current.ActualWidth, (int)_current.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(fe);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var f = File.Create(file);
        enc.Save(f);
    }

    // ================================================================ ventana
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    string _path = "";
    IntPtr _explorer;
    readonly Border _frame;
    readonly ContentControl _body = new();
    readonly TextBlock _title = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _meta = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    readonly Image _icon = new() { Width = 18, Height = 18, Margin = new Thickness(0, 0, 9, 0) };
    readonly Button _open;
    readonly DispatcherTimer _watch;
    MediaElement? _media;
    Size _want = new(560, 400);
    bool _closing;

    QuickLook(string path, IntPtr explorer)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Title = "Vista rápida";
        SetResourceReference(FontFamilyProperty, "Ui");
        SetResourceReference(ForegroundProperty, "Text");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        _meta.SetResourceReference(TextBlock.ForegroundProperty, "SubText");

        _open = HeaderButton("Abrir", "\uE8A7", () => OpenFile());
        var close = HeaderButton(null, "\uE711", () => CloseSoft());
        var header = new DockPanel { Height = 44, Margin = new Thickness(14, 0, 8, 0), LastChildFill = true };
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        DockPanel.SetDock(_open, System.Windows.Controls.Dock.Right);
        header.Children.Add(close);
        header.Children.Add(_open);
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { _icon, _title, _meta } };
        header.Children.Add(titleRow);
        header.MouseLeftButtonDown += (_, _) => { try { DragMove(); } catch { } };

        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "GlassLine");
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(line, 1); Grid.SetRow(_body, 2);
        grid.Children.Add(header); grid.Children.Add(line); grid.Children.Add(_body);

        _frame = new Border
        {
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), Child = grid, Margin = new Thickness(24, 16, 24, 32),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 8, Direction = 270, Opacity = 0.4 },
            RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(0.94, 0.94), Opacity = 0,
        };
        _frame.SetResourceReference(Border.BackgroundProperty, "MenuBg");
        _frame.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
        Content = _frame;

        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(Native.ExStyle(h) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            Place();
        };
        Loaded += (_, _) => Appear();
        // se cierra si el usuario se va a otra ventana (que no sea esta ni el Explorador)
        _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _watch.Tick += (_, _) =>
        {
            var fg = GetForegroundWindow();
            var me = new WindowInteropHelper(this).Handle;
            if (fg != _explorer && fg != me && fg != IntPtr.Zero) CloseSoft();
        };
        _watch.Start();
        if (_hook != null) _hook.Open = true;
        Load(path, explorer);
    }

    Button HeaderButton(string? text, string glyph, Action click)
    {
        var g = new TextBlock { Text = glyph, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        g.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Children = { g } };
        if (text != null) sp.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = sp, Style = (Style)Application.Current.FindResource("Btn"), Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(text == null ? 9 : 12, 5, text == null ? 9 : 12, 5), Focusable = false };
        b.Click += (_, _) => click();
        return b;
    }

    void OpenFile()
    {
        try { Process.Start(new ProcessStartInfo(_path) { UseShellExecute = true }); } catch (Exception ex) { App.Log(ex); }
        CloseSoft();
    }

    // ---------------------------------------------------------------- posición: centrada en el monitor del Explorador
    void Place()
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        var scr = System.Windows.Forms.Screen.FromHandle(_explorer);
        uint dpi = _explorer != IntPtr.Zero ? GetDpiForWindow(_explorer) : 0;
        double k = (dpi == 0 ? 96 : dpi) / 96.0;
        var wa = scr.WorkingArea;
        double maxW = wa.Width / k * 0.78, maxH = wa.Height / k * 0.84;
        double w = Math.Min(_want.Width, maxW), hh = Math.Min(_want.Height, maxH);
        // margen de la sombra + cabecera
        double totalW = w + 48, totalH = hh + 44 + 1 + 48;
        int pw = (int)(totalW * k), ph = (int)(totalH * k);
        SetWindowPos(h, new IntPtr(-1), wa.Left + (wa.Width - pw) / 2, wa.Top + (wa.Height - ph) / 2, pw, ph, 0x0010 /* NOACTIVATE */);
    }

    void Appear()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var d = TimeSpan.FromMilliseconds(170);
        _frame.BeginAnimation(OpacityProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
        var st = (ScaleTransform)_frame.RenderTransform;
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, d) { EasingFunction = ease });
    }

    public void CloseSoft()
    {
        if (_closing) return;
        _closing = true;
        _watch.Stop();
        StopMedia();
        if (_hook != null) _hook.Open = false;
        if (_current == this) _current = null;
        var d = TimeSpan.FromMilliseconds(120);
        var a = new DoubleAnimation(0, d);
        a.Completed += (_, _) => Close();
        var st = (ScaleTransform)_frame.RenderTransform;
        st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, d));
        st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, d));
        _frame.BeginAnimation(OpacityProperty, a);
    }

    void StopMedia()
    {
        if (_media == null) return;
        try { _media.Stop(); _media.Close(); } catch { }
        _media = null;
    }

    // ---------------------------------------------------------------- contenido
    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".ico", ".tif", ".tiff", ".webp", ".jfif", ".heic" };
    static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".log", ".json", ".xml", ".csv", ".ini", ".cfg", ".conf", ".yaml", ".yml", ".toml", ".cs", ".py", ".js", ".ts", ".tsx", ".jsx",
        ".html", ".htm", ".css", ".scss", ".bat", ".cmd", ".ps1", ".sh", ".c", ".cpp", ".h", ".hpp", ".java", ".kt", ".go", ".rs", ".php", ".rb",
        ".sql", ".reg", ".xaml", ".csproj", ".sln", ".props", ".gitignore", ".env", ".inf", ".srt", ".vue", ".svelte", ".lua", ".dart", ".swift",
    };
    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".3gp" };
    static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".wav", ".m4a", ".wma", ".aac", ".flac", ".ogg" };

    void Load(string path, IntPtr explorer)
    {
        _path = path;
        _explorer = explorer;
        StopMedia();
        bool dir = Directory.Exists(path);
        string ext = dir ? "" : Path.GetExtension(path);
        _title.Text = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;
        _icon.Source = Shell.Icon(path, 32);
        _meta.Text = Describe(path, dir);
        _open.Visibility = Visibility.Visible;
        try
        {
            if (dir) Generic(path, true);
            else if (ImageExt.Contains(ext)) ShowImage(path);
            else if (TextExt.Contains(ext) || IsSmallText(path)) ShowText(path);
            else if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) _ = ShowPdf(path);
            else if (VideoExt.Contains(ext)) ShowMedia(path, true);
            else if (AudioExt.Contains(ext)) ShowMedia(path, false);
            else Generic(path, false);
        }
        catch (Exception ex) { App.Log(ex); Generic(path, false); }
        Place();
    }

    static string Describe(string path, bool dir)
    {
        try
        {
            if (dir)
            {
                int n = 0;
                try { n = Directory.EnumerateFileSystemEntries(path).Take(10000).Count(); } catch { }
                return $"Carpeta · {n} elemento{(n == 1 ? "" : "s")}";
            }
            var fi = new FileInfo(path);
            return $"{Size(fi.Length)} · {fi.LastWriteTime.ToString("d MMM yyyy, HH:mm", WidgetWindow.Culture)}";
        }
        catch { return ""; }
    }

    static string Size(long b) => b switch
    {
        < 1024 => $"{b} bytes",
        < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{b / 1048576.0:0.#} MB",
        _ => $"{b / 1073741824.0:0.##} GB",
    };

    static bool IsSmallText(string path)
    {
        // archivos sin extensión conocida pero de texto (README, LICENSE…)
        try
        {
            var fi = new FileInfo(path);
            if (fi.Length == 0 || fi.Length > 512 * 1024 || Path.GetExtension(path).Length > 0) return false;
            var buf = new byte[Math.Min(4096, (int)fi.Length)];
            using var f = File.OpenRead(path);
            int r = f.Read(buf, 0, buf.Length);
            return !buf.Take(r).Any(b => b == 0);
        }
        catch { return false; }
    }

    void ShowImage(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri(path);
        bmp.CacheOption = BitmapCacheOption.OnLoad; // no bloquear el archivo
        bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        bmp.DecodePixelWidth = 2400;
        bmp.EndInit();
        bmp.Freeze();
        double w = bmp.PixelWidth, h = bmp.PixelHeight;
        // tamaño natural en DIP, dentro de los límites
        double scale = Math.Min(1, Math.Min(1500 / w, 1000 / h));
        _want = new Size(Math.Max(360, w * scale), Math.Max(240, h * scale));
        _body.Content = new Image { Source = bmp, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 0) };
        RenderOptions.SetBitmapScalingMode((Image)_body.Content, BitmapScalingMode.HighQuality);
        _meta.Text += $" · {bmp.PixelWidth} × {bmp.PixelHeight}";
    }

    void ShowText(string path)
    {
        string text;
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var r = new StreamReader(f, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            var buf = new char[300_000];
            int n = r.ReadBlock(buf, 0, buf.Length);
            text = new string(buf, 0, n) + (r.EndOfStream ? "" : "\n\n… (vista previa recortada)");
        }
        var tb = new TextBox
        {
            Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(16, 12, 16, 12),
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, Focusable = false,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        tb.SetResourceReference(ForegroundProperty, "Text");
        tb.Loaded += (_, _) => { tb.ScrollToHome(); tb.CaretIndex = 0; };
        _want = new Size(820, 600);
        _body.Content = tb;
    }

    async Task ShowPdf(string path)
    {
        _want = new Size(760, 900);
        var pages = new StackPanel { Margin = new Thickness(16) };
        var scroll = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _body.Content = scroll;
        var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        var doc = await global::Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
        if (_path != path) return;
        _meta.Text += $" · {doc.PageCount} página{(doc.PageCount == 1 ? "" : "s")}";
        for (uint i = 0; i < Math.Min(doc.PageCount, 12u); i++)
        {
            using var page = doc.GetPage(i);
            using var ms = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ms, new global::Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 1400 });
            if (_path != path) return;
            ms.Seek(0);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms.AsStream();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            pages.Children.Add(new Border
            {
                Margin = new Thickness(0, 0, 0, 14), Background = Brushes.White, CornerRadius = new CornerRadius(4),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.25 },
                Child = new Image { Source = bmp, Stretch = Stretch.Uniform },
            });
        }
        if (doc.PageCount > 12) pages.Children.Add(new TextBlock { Text = $"… y {doc.PageCount - 12} páginas más. Ábrelo para verlas todas.", Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center });
    }

    void ShowMedia(string path, bool video)
    {
        _media = new MediaElement { Source = new Uri(path), LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform, Volume = 0.8 };
        var me = _media;
        var progress = new Border { Height = 3, HorizontalAlignment = HorizontalAlignment.Left, Width = 0, CornerRadius = new CornerRadius(1.5) };
        progress.SetResourceReference(Border.BackgroundProperty, "Accent");
        var playGlyph = new TextBlock { Text = "\uE769", FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
        playGlyph.SetResourceReference(TextBlock.FontFamilyProperty, "Icons");
        var play = new Button { Content = playGlyph, Style = (Style)Application.Current.FindResource("Btn"), Padding = new Thickness(12, 6, 12, 6), Focusable = false };
        bool playing = true;
        void Toggle() { if (playing) me.Pause(); else me.Play(); playing = !playing; playGlyph.Text = playing ? "\uE769" : "\uE768"; }
        play.Click += (_, _) => Toggle();
        var time = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        time.SetResourceReference(TextBlock.ForegroundProperty, "SubText");
        var track = new Grid { Height = 3, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var trackBg = new Border { CornerRadius = new CornerRadius(1.5) };
        trackBg.SetResourceReference(Border.BackgroundProperty, "TrackOff");
        track.Children.Add(trackBg); track.Children.Add(progress);
        var bar = new DockPanel { Margin = new Thickness(14, 8, 14, 12) };
        DockPanel.SetDock(play, System.Windows.Controls.Dock.Left); DockPanel.SetDock(time, System.Windows.Controls.Dock.Right);
        bar.Children.Add(play); bar.Children.Add(time); bar.Children.Add(track);
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        tick.Tick += (_, _) =>
        {
            if (_media != me) { tick.Stop(); return; }
            if (!me.NaturalDuration.HasTimeSpan) return;
            var tot = me.NaturalDuration.TimeSpan; var pos = me.Position;
            progress.Width = track.ActualWidth * Math.Clamp(pos.TotalSeconds / Math.Max(0.1, tot.TotalSeconds), 0, 1);
            time.Text = $"{pos:m\\:ss} / {tot:m\\:ss}";
        };
        me.MediaOpened += (_, _) =>
        {
            if (video && me.NaturalVideoWidth > 0)
            {
                double s = Math.Min(1, Math.Min(1280.0 / me.NaturalVideoWidth, 720.0 / me.NaturalVideoHeight));
                _want = new Size(Math.Max(420, me.NaturalVideoWidth * s), Math.Max(240, me.NaturalVideoHeight * s) + 50);
                Place();
            }
        };
        me.MediaFailed += (_, _) => { if (_media == me) { StopMedia(); Generic(path, false); Place(); } };
        me.MediaEnded += (_, _) => { me.Position = TimeSpan.Zero; me.Pause(); playing = false; playGlyph.Text = "\uE768"; };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        FrameworkElement visual;
        if (video)
        {
            visual = new Border { Background = Brushes.Black, Child = me, CornerRadius = new CornerRadius(0) };
            visual.MouseLeftButtonUp += (_, _) => Toggle();
            _want = new Size(800, 500);
        }
        else
        {
            var thumb = Shell.Thumbnail(path, 256);
            visual = new Grid { Children = { new Image { Source = thumb, Width = 150, Height = 150, Margin = new Thickness(0, 24, 0, 8) }, me } };
            me.Visibility = Visibility.Collapsed;
            _want = new Size(480, 280);
        }
        Grid.SetRow(bar, 1);
        grid.Children.Add(visual); grid.Children.Add(bar);
        _body.Content = grid;
        me.Play();
        tick.Start();
    }

    void Generic(string path, bool dir)
    {
        var thumb = Shell.Thumbnail(path, 512) ?? (Shell.Icon(path, 256) as BitmapSource);
        var img = new Image { Source = thumb, MaxWidth = 380, MaxHeight = 300, Stretch = Stretch.Uniform, Margin = new Thickness(24, 24, 24, 10) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        string type = dir ? "Carpeta" : TypeName(path);
        var name = new TextBlock { Text = Path.GetFileName(path.TrimEnd('\\')), FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(24, 0, 24, 0) };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "UiDisplay");
        var sub = new TextBlock { Text = type, FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 24) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "SubText");
        _body.Content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { img, name, sub } };
        _want = new Size(480, 440);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string path, uint attr, ref SHFILEINFO info, uint size, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEINFO { public IntPtr hIcon; public int iIcon; public uint attr; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string display; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type; }

    static string TypeName(string path)
    {
        var info = new SHFILEINFO();
        SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x400 /* SHGFI_TYPENAME */);
        return string.IsNullOrEmpty(info.type) ? "Archivo" : info.type;
    }
}
