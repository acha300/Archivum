using System.Windows;

namespace OrganizadorArchivos;

/// <summary>Pide un nombre nuevo para un archivo o carpeta.</summary>
public partial class RenameWindow : Window
{
    readonly string oldName;
    readonly bool isFolder;
    readonly Func<string, string?> validate;

    /// <summary>Cómo se limpia lo escrito (los nombres de archivo no pueden acabar en punto; las etiquetas sí).</summary>
    Func<string, string> cleanName = LibraryService.CleanName;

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

    /// <summary>La misma ventana, para escribir el nombre de una carpeta nueva.</summary>
    public static RenameWindow ForNewFolder(Func<string, string?> validate)
    {
        var w = new RenameWindow("", true, validate) { Title = L.T("New folder", "Nueva carpeta") };
        w.HeaderText.Text = w.Title;
        w.NameLabel.Text = L.T("Folder name", "Nombre de la carpeta");
        w.OkButton.Content = L.T("Create", "Crear");
        return w;
    }

    /// <summary>La misma ventana, para escribir el nombre de una etiqueta nueva.</summary>
    public static RenameWindow ForNewTag(Func<string, string?> validate)
    {
        var w = new RenameWindow("", true, validate) { Title = L.T("New tag", "Nueva etiqueta"), cleanName = n => n.Trim() };
        w.HeaderText.Text = w.Title;
        w.NameLabel.Text = L.T("Tag name", "Nombre de la etiqueta");
        w.OkButton.Content = L.T("Create", "Crear");
        return w;
    }

    /// <summary>La misma ventana, para confirmar que se elimina una carpeta: hay que escribir su nombre.</summary>
    public static RenameWindow ForDelete(string folder, string info)
    {
        bool Same(string typed) => typed.Equals(folder, StringComparison.CurrentCultureIgnoreCase);
        var w = new RenameWindow("", true, n => Same(n) ? null : L.T("The name does not match.", "El nombre no coincide.")) { Title = L.T("Delete folder", "Eliminar carpeta") };
        w.HeaderText.Text = L.T($"Delete the folder “{folder}”", $"Eliminar la carpeta «{folder}»");
        w.InfoText.Text = info;
        w.InfoText.Visibility = Visibility.Visible;
        w.NameLabel.Text = L.T($"To confirm, type its name: {folder}", $"Para confirmar, escribe su nombre: {folder}");
        w.OkButton.Content = L.T("Send to Recycle Bin", "Enviar a la papelera");
        w.OkButton.SetResourceReference(BackgroundProperty, "Danger");
        w.OkButton.SetResourceReference(BorderBrushProperty, "Danger");
        w.OkButton.IsEnabled = false;
        w.NameBox.TextChanged += (_, _) => w.OkButton.IsEnabled = Same(LibraryService.CleanName(w.NameBox.Text));
        return w;
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = cleanName(NameBox.Text);
        if (!isFolder && Path.GetExtension(name).Length == 0 && Path.GetExtension(oldName).Length > 0)
            name += Path.GetExtension(oldName); // si se borró la extensión, se conserva la original

        if (name == oldName && name.Length > 0) { DialogResult = false; return; }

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
