using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>
/// Cuadro de mensaje con los colores de la app (claro / oscuro), en lugar del MessageBox de Windows.
/// No hace el sonido de Windows. Se usa igual que MessageBox.Show.
/// </summary>
public partial class AppDialog : Window
{
    MessageBoxResult result = MessageBoxResult.None;
    MessageBoxResult cancelResult = MessageBoxResult.None;

    AppDialog() => InitializeComponent();

    public static MessageBoxResult Show(string text, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
        string? yesText = null, string? noText = null)
        => Show(null, text, title, buttons, image, yesText, noText);

    /// <param name="yesText">Texto del botón de confirmar (por defecto «Sí» / «Aceptar»).</param>
    /// <param name="noText">Texto del botón de cancelar (por defecto «No» / «Cancelar»).</param>
    public static MessageBoxResult Show(Window? owner, string text, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
        string? yesText = null, string? noText = null)
    {
        var dlg = new AppDialog();
        dlg.Title = title;
        dlg.TitleText.Text = title;
        dlg.MessageText.Text = text;

        if (owner != null && owner.IsLoaded && owner.IsVisible) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // Icono: color de la app según el tipo de mensaje
        var (glyph, colorKey) = image switch
        {
            MessageBoxImage.Error => ("", "Danger"),
            MessageBoxImage.Warning => ("", "Danger"),
            MessageBoxImage.Question => ("", "Accent"),
            MessageBoxImage.Information => ("", "Accent"),
            _ => ("", "Accent"),
        };
        if (glyph.Length == 0) dlg.IconCircle.Visibility = Visibility.Collapsed;
        else
        {
            var brush = (Brush)Application.Current.Resources[colorKey];
            dlg.IconGlyph.Text = glyph;
            dlg.IconGlyph.Foreground = brush;
            var tint = brush is SolidColorBrush s ? s.Color : Colors.Gray;
            dlg.IconCircle.Background = new SolidColorBrush(Color.FromArgb(0x2E, tint.R, tint.G, tint.B));
        }

        // Un aviso con Sí/No es una acción peligrosa (eliminar): el botón de confirmar va en rojo
        bool danger = image == MessageBoxImage.Warning && buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel
                      || image == MessageBoxImage.Warning && buttons == MessageBoxButton.OKCancel;

        switch (buttons)
        {
            case MessageBoxButton.OK:
                dlg.AddButton(yesText ?? L.T("OK", "Aceptar"), MessageBoxResult.OK, primary: true, danger: false);
                dlg.cancelResult = MessageBoxResult.OK;
                break;
            case MessageBoxButton.OKCancel:
                dlg.AddButton(noText ?? L.T("Cancel", "Cancelar"), MessageBoxResult.Cancel, false, false);
                dlg.AddButton(yesText ?? L.T("OK", "Aceptar"), MessageBoxResult.OK, true, danger);
                dlg.cancelResult = MessageBoxResult.Cancel;
                break;
            case MessageBoxButton.YesNo:
                dlg.AddButton(noText ?? "No", MessageBoxResult.No, false, false);
                dlg.AddButton(yesText ?? L.T("Yes", "Sí"), MessageBoxResult.Yes, true, danger);
                dlg.cancelResult = MessageBoxResult.No;
                break;
            case MessageBoxButton.YesNoCancel:
                dlg.Width = 500; // caben los tres botones
                dlg.AddButton(L.T("Cancel", "Cancelar"), MessageBoxResult.Cancel, false, false);
                dlg.AddButton(noText ?? "No", MessageBoxResult.No, false, false);
                dlg.AddButton(yesText ?? L.T("Yes", "Sí"), MessageBoxResult.Yes, true, danger);
                dlg.cancelResult = MessageBoxResult.Cancel;
                break;
        }

        dlg.ShowDialog();
        return dlg.result == MessageBoxResult.None ? dlg.cancelResult : dlg.result;
    }

    void AddButton(string text, MessageBoxResult value, bool primary, bool danger)
    {
        var b = new Button { Content = text, MinWidth = 86, Margin = new Thickness(6, 0, 0, 0) };
        if (danger) b.Style = (Style)Resources["DangerFill"];
        else if (primary) b.Style = (Style)FindResource("PrimaryButton");
        else b.Style = (Style)FindResource("BaseButton");
        b.Click += (_, _) => { result = value; Close(); };
        if (primary)
        {
            b.IsDefault = true;
            Loaded += (_, _) => b.Focus();
        }
        ButtonsPanel.Children.Add(b);
    }

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            result = cancelResult;
            Close();
            e.Handled = true;
        }
    }

    void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    void Close_Click(object sender, RoutedEventArgs e)
    {
        result = cancelResult;
        Close();
    }
}
