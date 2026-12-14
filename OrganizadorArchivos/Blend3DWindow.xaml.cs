using System.Diagnostics;
using System.Windows;
using System.Windows.Input;

namespace OrganizadorArchivos;

/// <summary>Ventana grande para ver la malla de un .blend en 3D.</summary>
public partial class Blend3DWindow : Window
{
    readonly string path;

    public Blend3DWindow(string path)
    {
        InitializeComponent();
        this.path = path;
        TitleText.Text = Path.GetFileName(path);
        Title = L.T($"{Path.GetFileName(path)} - 3D viewer", $"{Path.GetFileName(path)} - Visor 3D");
        if (!BlendFile.IsBlend(path)) OpenButton.Content = L.T("Open with Windows", "Abrir con Windows"); // glb, fbx...: su programa

        Mesh.Loaded3D += (_, _) =>
        {
            InfoText.Text = Mesh.Info;
            WireToggle.IsEnabled = Mesh.HasModel;
        };
        Loaded += async (_, _) => await Mesh.LoadAsync(path);
    }

    async void WireToggle_Click(object sender, RoutedEventArgs e)
    {
        WireToggle.IsEnabled = false;
        Cursor = Cursors.Wait;
        bool ok = await Mesh.SetWireAsync(WireToggle.IsChecked == true);
        Cursor = null;
        WireToggle.IsEnabled = true;
        if (!ok)
        {
            WireToggle.IsChecked = false;
            AppDialog.Show(this, L.T("The model has too many edges to draw.", "El modelo tiene demasiadas aristas para dibujarlas."), L.T("3D viewer", "Visor 3D"),
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    void Reset_Click(object sender, RoutedEventArgs e) => Mesh.ResetView();

    void OpenBlender_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            AppDialog.Show(this, L.T("The file could not be opened.\n\n", "No se pudo abrir el archivo.\n\n") + ex.Explain(), L.T("3D viewer", "Visor 3D"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.Home) Mesh.ResetView();
    }
}
