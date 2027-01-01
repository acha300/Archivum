using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

namespace OrganizadorArchivos;

/// <summary>Ventana para elegir carpeta y etiquetas (al subir o al editar).</summary>
public partial class FileDetailsWindow : Window
{
    readonly LibraryService svc;
    readonly ObservableCollection<TagChoice> choices;

    /// <summary>La carpeta elegida (si se escribió un nombre nuevo, ya está creada). "" = dejar cada cosa donde está.</summary>
    public string SelectedYear { get; private set; } = "";
    public List<string> SelectedTagIds { get; private set; } = new();
    /// <summary>Al subir: quitar los originales de donde estaban.</summary>
    public bool MoveOriginals => MoveBox.IsChecked == true;

    /// <summary>Muestra la opción de mover en lugar de copiar.</summary>
    public void OfferMove(bool isChecked)
    {
        MovePanel.Visibility = Visibility.Visible;
        MoveBox.IsChecked = isChecked;
    }

    public FileDetailsWindow(LibraryService svc, IList<string> fileNames, string? year,
        IEnumerable<string> preselectedTagIds, string title, string okText, int? fileCount = null,
        string? countUnit = null, string? tagsHint = null, bool confirmed = false, bool onlyFolders = false, bool severalFolders = false)
    {
        InitializeComponent();
        this.svc = svc;
        this.confirmed = confirmed;
        this.onlyFolders = onlyFolders;

        Title = title;
        int count = fileCount ?? fileNames.Count; countUnit ??= L.T("files", "archivos");
        HeaderText.Text = count == 1 ? title : $"{title} ({count} {countUnit})";
        if (tagsHint != null)
        {
            TagsHint.Text = tagsHint;
            TagsHint.Visibility = Visibility.Visible;
        }
        FilesText.Text = string.Join("\n", fileNames);
        OkButton.Content = okText;

        var years = svc.MainFolders();
        YearCombo.ItemsSource = years;
        this.severalFolders = severalFolders;
        if (severalFolders) FolderHint.Text = L.T("They are in several folders. Leave it empty to keep each one where it is, or choose one to move them all there.",
                                                  "Están en varias carpetas. Déjalo vacío para que cada uno siga donde está, o elige una para moverlos todos ahí.");
        else YearCombo.SelectedItem = year ?? svc.FindMainFolder(DateTime.Now.Year.ToString()) ?? years[^1];

        var pre = preselectedTagIds.ToHashSet();
        choices = new ObservableCollection<TagChoice>(svc.Data.Tags
            .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new TagChoice(t, pre.Contains(t.Id))));
        TagsList.ItemsSource = choices;
        foreach (var c in choices) c.PropertyChanged += Choice_Changed;
        UpdateNoTags();
        UpdateEnabled();
    }

    // ---------- Etiqueta única «carpeta» ----------

    /// <summary>Ya confirmado (fuera de «Nuevos»): para cambiar entre «carpeta» y otras hay que quitar primero.</summary>
    readonly bool confirmed;
    /// <summary>Solo se editan carpetas: «Favorito» no se puede poner.</summary>
    readonly bool onlyFolders;
    /// <summary>Lo que se edita está en carpetas distintas: se puede dejar sin elegir para no mover nada.</summary>
    readonly bool severalFolders;
    bool normalizing;

    void Choice_Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TagChoice.IsChecked) || normalizing || sender is not TagChoice changed) return;
        normalizing = true;
        try
        {
            // «carpeta» va sola: al marcarla se desmarcan las demás, y al marcar otra se desmarca «carpeta»
            if (changed.IsChecked)
                foreach (var c in choices)
                    if (c != changed && (changed.FileTag.IsUnique || c.FileTag.IsUnique)) c.IsChecked = false;
        }
        finally { normalizing = false; }
        UpdateEnabled();
    }

    void UpdateEnabled()
    {
        var current = choices.Where(c => c.IsChecked).Select(c => c.FileTag).ToList();
        foreach (var c in choices) c.IsEnabled = TagRules.CanToggle(current, c.FileTag, confirmed, onlyFolders);
    }

    void UpdateNoTags() =>
        NoTagsText.Visibility = choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void AddTag()
    {
        var name = NewTagBox.Text.Trim();
        if (name.Length == 0) return;

        var existing = choices.FirstOrDefault(c => c.FileTag.IsNamed(name));
        if (existing != null)
        {
            if (existing.IsEnabled) existing.IsChecked = true;
        }
        else
        {
            if (TagNames.Validate(name, svc.Data.Tags) is string problem)
            {
                AppDialog.Show(this, problem, L.T("New tag", "Nueva etiqueta"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var tag = new FileTag { Name = name, Color = ColorUtil.NextColor(svc.Data.Tags.Count) };
            svc.Data.Tags.Add(tag);
            var choice = new TagChoice(tag, false);
            choice.PropertyChanged += Choice_Changed;
            choices.Add(choice);
            UpdateEnabled();
            if (choice.IsEnabled) choice.IsChecked = true;
        }
        NewTagBox.Clear();
        UpdateNoTags();
    }

    void AddTag_Click(object sender, RoutedEventArgs e) => AddTag();

    void NewTagBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddTag();
        e.Handled = true; // que Enter no confirme toda la ventana
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = LibraryService.CleanName(YearCombo.Text);
        var folder = severalFolders && name.Length == 0 ? "" : svc.FindMainFolder(name);
        if (folder == null)
        {
            // Nombre nuevo: se crea la carpeta
            var problem = LibraryService.CheckName(svc.Root, "", name);
            try { if (problem == null) svc.AddYear(folder = name); }
            catch (Exception ex) { problem = ex.Explain(); }
            if (problem != null)
            {
                AppDialog.Show(this, problem, L.T("Folder", "Carpeta"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
        }
        if (NewTagBox.Text.Trim().Length > 0) AddTag(); // etiqueta escrita pero sin pulsar "Crear"

        SelectedYear = folder!;
        SelectedTagIds = choices.Where(c => c.IsChecked).Select(c => c.FileTag.Id).ToList();
        DialogResult = true;
    }
}
