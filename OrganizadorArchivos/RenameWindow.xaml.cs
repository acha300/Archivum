using System.Windows;

namespace OrganizadorArchivos;

/// <summary>Pide un nombre nuevo para un archivo o carpeta.</summary>
public partial class RenameWindow : Window
{
    readonly string oldName;
    readonly bool isFolder;
    readonly Func<string, string?> validate;

    public string NewName { get; private set; } = "";

    /// <param name="validate">Devuelve un mensaje de error, o null si el nombre sirve.</param>
    public RenameWindow(string oldName, bool isFolder, Func<string, string?> validate)
    {
        InitializeComponent();
        this.oldName = oldName;
        this.isFolder = isFolder;
        this.validate = validate;
        HeaderText.Text = isFolder ? L.T($"Rename the folder “{oldName}”", $"Cambiar nombre de la carpeta «{oldName}»") : L.T($"Rename “{oldName}”", $"Cambiar nombre de «{oldName}»");
        NameBox.Text = oldName;
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            // Como en el Explorador: se selecciona el nombre sin la extensión
            int len = isFolder ? oldName.Length : Path.GetFileNameWithoutExtension(oldName).Length;
            NameBox.Select(0, len > 0 ? len : oldName.Length);
        };
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim().TrimEnd('.');
        if (!isFolder && Path.GetExtension(name).Length == 0 && Path.GetExtension(oldName).Length > 0)
            name += Path.GetExtension(oldName); // si se borró la extensión, se conserva la original

        if (name == oldName) { DialogResult = false; return; }

        var error = validate(name);
        if (error != null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        NewName = name;
        DialogResult = true;
    }
}
