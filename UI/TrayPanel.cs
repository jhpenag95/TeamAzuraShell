using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AzuraShell.Core;

namespace AzuraShell.UI;

/// <summary>
/// Panel propio de la bandeja del sistema: los íconos de los programas con el diseño de Azura.
/// Los clics se entregan al programa como si fueran en la barra de Windows.
/// </summary>
public sealed class TrayPanel : Flyout
{
    readonly TrayService _svc;
    readonly WrapPanel _grid = new() { Orientation = Orientation.Horizontal };
    readonly TextBlock _empty = Sub("No hay íconos en la bandeja", 12);
    const int Cols = 6, Cell = 40;

    public static void Toggle(TrayService svc, bool below) => Toggle(() => { svc.Prune(); return new TrayPanel(svc, below); });
    public static void CloseIfOpen() => CloseAll();

    TrayPanel(TrayService svc, bool below) : base(below, "Azura Bandeja")
    {
        _svc = svc;
        _grid.MaxWidth = Cols * Cell;
        _empty.Margin = new Thickness(4, 6, 4, 6);
        var title = Heading("Bandeja del sistema");
        title.Margin = new Thickness(4, 0, 4, 8);
        var hint = Sub("Clic: abrir · Clic derecho: menú", 11);
        hint.Margin = new Thickness(4, 8, 4, 0);

        var body = new StackPanel();
        body.Children.Add(title);
        body.Children.Add(_grid);
        body.Children.Add(_empty);
        body.Children.Add(hint);
        Card.Padding = new Thickness(12, 10, 12, 10);
        Card.Child = body;

        Build();
        _svc.Icons.CollectionChanged += OnIconsChanged;
    }

    protected override void OnClosedPanel() => _svc.Icons.CollectionChanged -= OnIconsChanged;

    void OnIconsChanged(object? s, NotifyCollectionChangedEventArgs e) => Build();

    void Build()
    {
        _grid.Children.Clear();
        foreach (var ic in _svc.Icons)
        {
            if (ic.Hidden) continue;
            _grid.Children.Add(MakeCell(ic));
        }
        _empty.Visibility = _grid.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    FrameworkElement MakeCell(TrayIcon ic)
    {
        var img = new Image { Width = 20, Height = 20, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetBinding(Image.SourceProperty, new Binding(nameof(TrayIcon.Icon)) { Source = ic });
        var b = new Border { Width = Cell - 4, Height = Cell - 4, Margin = new Thickness(2), Background = Brushes.Transparent, Child = img, Cursor = Cursors.Hand };
        b.SetResourceReference(Border.CornerRadiusProperty, "RadiusS");
        var tip = new ToolTip();
        tip.SetBinding(ContentControl.ContentProperty, new Binding(nameof(TrayIcon.Tip)) { Source = ic });
        b.ToolTip = tip;
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "CardHover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { if (e.ClickCount < 2) Fire(ic, false); };
        b.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) Fire(ic, false, dbl: true); };
        b.MouseRightButtonUp += (_, e) => { e.Handled = true; Fire(ic, true); };
        return b;
    }

    void Fire(TrayIcon ic, bool right, bool dbl = false)
    {
        // primero se entrega el clic (Azura aún está al frente y puede ceder el foco), luego se cierra el panel
        ic.Click(right, dbl);
        Dispatcher.BeginInvoke(CloseAnimated, System.Windows.Threading.DispatcherPriority.Background);
    }
}
