using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace OrganizadorArchivos;

/// <summary>Visor grande de fotos y videos. Flechas ← → para pasar, Espacio para pausar, Esc para cerrar.</summary>
public partial class ViewerWindow : Window
{
    readonly IList<FileRow> items;
    int index;

    public ViewerWindow(IList<FileRow> items, int startIndex)
    {
        InitializeComponent();
        this.items = items;
        index = startIndex;
        ShowCurrent();
    }

    void ShowCurrent()
    {
        var row = items[index];
        NameText.Text = row.Name;
        Title = L.T($"{row.Name} — Viewer", $"{row.Name} — Visor");
        CounterText.Text = items.Count > 1 ? L.T($"{index + 1} of {items.Count}", $"{index + 1} de {items.Count}") : "";
        PrevButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index < items.Count - 1;
        PrevButton.Visibility = NextButton.Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        Viewer.Show(row.FullPath);
    }

    void Move(int delta)
    {
        int next = index + delta;
        if (next < 0 || next >= items.Count) return;
        index = next;
        ShowCurrent();
    }

    void Prev_Click(object sender, RoutedEventArgs e) => Move(-1);
    void Next_Click(object sender, RoutedEventArgs e) => Move(1);

    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Left: Move(-1); break;
            case Key.Right: Move(1); break;
            case Key.Space: Viewer.TogglePlay(); break;
            case Key.PageDown or Key.Down: Viewer.MoveDown(1, e.Key == Key.PageDown); break;
            case Key.PageUp or Key.Up: Viewer.MoveDown(-1, e.Key == Key.PageUp); break;
            case Key.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        Viewer.Release(); // pausar antes de abrir en otro programa
        try { Process.Start(new ProcessStartInfo(items[index].FullPath) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            AppDialog.Show(this, L.T("The file could not be opened.\n\n", "No se pudo abrir el archivo.\n\n") + ex.Explain(), L.T("Viewer", "Visor"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Window_Closed(object? sender, EventArgs e) => Viewer.Release();
}
