using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>Modo claro / oscuro. Cambia los colores del programa al momento (sin reiniciar).</summary>
public class Theme : INotifyPropertyChanged
{
    public static Theme Current { get; } = new();

    bool isDark;
    public bool IsDark
    {
        get => isDark;
        private set
        {
            if (isDark == value) return;
            isDark = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDark)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    static readonly Dictionary<string, (string Light, string Dark)> Colors = new()
    {
        ["Accent"] = ("#2563EB", "#3B82F6"),
        ["Danger"] = ("#DC2626", "#F87171"),
        ["SidebarBg"] = ("#E4E7EB", "#1B1F26"),
        ["Line"] = ("#D3D7DD", "#323843"),
        ["Muted"] = ("#626A77", "#9CA3AF"),
        ["WindowBg"] = ("#EEF0F3", "#14171C"),
        ["Text"] = ("#111827", "#E5E7EB"),
        ["Card"] = ("#F8F9FA", "#232830"),
        ["Hover"] = ("#DCE0E5", "#2E3440"),
        ["Track"] = ("#DADDE2", "#2B3038"),
        ["ScrollThumb"] = ("#B4B9C0", "#4B5260"),
        ["Selected"] = ("#CCE4FF", "#1E3F66"),
        ["SelectedInactive"] = ("#D9DFE8", "#2A3442"),
    };

    /// <summary>Colores del sistema que usan los controles normales de Windows (cuadros de texto, listas...).
    /// En modo claro se dejan los de Windows.</summary>
    static readonly (object Key, string Dark)[] SystemOverrides =
    {
        (SystemColors.WindowBrushKey, "#14171C"),
        (SystemColors.WindowTextBrushKey, "#E5E7EB"),
        (SystemColors.ControlTextBrushKey, "#E5E7EB"),
        (SystemColors.ControlBrushKey, "#232830"),
        (SystemColors.GrayTextBrushKey, "#8B93A1"),
        (SystemColors.HighlightBrushKey, "#1E4E8C"),
        (SystemColors.HighlightTextBrushKey, "#FFFFFF"),
        (SystemColors.InactiveSelectionHighlightBrushKey, "#2A3A52"),
        (SystemColors.InactiveSelectionHighlightTextBrushKey, "#E5E7EB"),
        (SystemColors.MenuBrushKey, "#232830"),
        (SystemColors.MenuTextBrushKey, "#E5E7EB"),
        (SystemColors.InfoBrushKey, "#232830"),
        (SystemColors.InfoTextBrushKey, "#E5E7EB"),
    };

    static bool hooked;

    public static void Apply(bool dark)
    {
        var res = Application.Current.Resources;
        foreach (var (key, (light, darkHex)) in Colors)
            res[key] = Brush(dark ? darkHex : light);
        foreach (var (key, hex) in SystemOverrides)
        {
            if (dark) res[key] = Brush(hex);
            else res.Remove(key);
        }
        Current.IsDark = dark;

        // Barra de título oscura (Windows 10 / 11) en todas las ventanas, también las que se abran después
        if (!hooked)
        {
            hooked = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => SetTitleBar((Window)s, Current.IsDark)));
        }
        foreach (Window w in Application.Current.Windows) SetTitleBar(w, dark);
    }

    static SolidColorBrush Brush(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    static void SetTitleBar(Window w, bool dark)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int v = dark ? 1 : 0;
        // 20 en Windows 10 20H1 en adelante; 19 en versiones anteriores
        if (DwmSetWindowAttribute(hwnd, 20, ref v, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref v, 4);
        // Que Windows vuelva a pintar la barra de título
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
    }
}
