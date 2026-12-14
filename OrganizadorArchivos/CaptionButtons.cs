using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>
/// Botones de minimizar, maximizar y cerrar para las ventanas sin la barra de título de Windows
/// (las que usan WindowChrome). En las ventanas de tamaño fijo solo se ve el de cerrar.
/// </summary>
public class CaptionButtons : StackPanel
{
    /// <summary>Para los visores, que son oscuros también con el tema claro.</summary>
    public bool OnDark { get; set; }

    Window? window;
    Button? maxButton;

    public CaptionButtons()
    {
        Orientation = Orientation.Horizontal;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Loaded += (_, _) => Build();
    }

    void Build()
    {
        if (window != null || (window = Window.GetWindow(this)) == null) return; // solo la primera vez
        if (OnDark)
        {
            Resources["Text"] = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
            Resources["Hover"] = new SolidColorBrush(Color.FromRgb(0x37, 0x41, 0x51));
        }
        if (window.ResizeMode != ResizeMode.NoResize)
        {
            Add("\uE921", L.T("Minimize", "Minimizar"), "CaptionButton", () => window.WindowState = WindowState.Minimized);
            maxButton = Add("\uE922", L.T("Maximize", "Maximizar"), "CaptionButton", () =>
                window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            window.StateChanged += (_, _) => UpdateState();
        }
        Add("\uE8BB", L.T("Close", "Cerrar"), "CloseCaptionButton", window.Close);
    }

    Button Add(string glyph, string tip, string style, Action click)
    {
        var b = new Button { Content = glyph, ToolTip = tip, Style = (Style)Application.Current.FindResource(style) };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        Children.Add(b);
        return b;
    }

    void UpdateState()
    {
        bool max = window!.WindowState == WindowState.Maximized;
        // Maximizada, Windows deja la ventana un poco más grande que la pantalla: se compensa con un margen
        var t = SystemParameters.WindowNonClientFrameThickness;
        if (window.Content is FrameworkElement root)
            root.Margin = max ? new Thickness(t.Left, t.Left, t.Right, t.Bottom) : new Thickness(0);
        maxButton!.Content = max ? "\uE923" : "\uE922";
        maxButton.ToolTip = max ? L.T("Restore", "Restaurar") : L.T("Maximize", "Maximizar");
    }
}
