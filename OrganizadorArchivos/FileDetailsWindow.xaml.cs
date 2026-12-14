using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;

namespace OrganizadorArchivos;

/// <summary>Ventana para elegir año y etiquetas (al subir o al editar).</summary>
public partial class FileDetailsWindow : Window
{
    readonly LibraryService svc;
    readonly ObservableCollection<TagChoice> choices;

    public int SelectedYear { get; private set; }
    public List<string> SelectedTagIds { get; private set; } = new();
    /// <summary>Al subir: quitar los originales de donde estaban.</summary>
    public bool MoveOriginals => MoveBox.IsChecked == true;

    /// <summary>Muestra la opción de mover en lugar de copiar.</summary>
    public void OfferMove(bool isChecked)
    {
        MovePanel.Visibility = Visibility.Visible;
        MoveBox.IsChecked = isChecked;
    }

    public FileDetailsWindow(LibraryService svc, IList<string> fileNames, int? year,
        IEnumerable<string> preselectedTagIds, string title, string okText, int? fileCount = null,
        string? countUnit = null, string? tagsHint = null, bool confirmed = false, bool onlyFolders = false)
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

        var years = svc.Data.Years.OrderBy(y => y).ToList();
        YearCombo.ItemsSource = years;
        int now = DateTime.Now.Year;
        YearCombo.SelectedItem = year ?? (years.Contains(now) ? now : years.Max());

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
        if (YearCombo.SelectedItem is not int y)
        {
            AppDialog.Show(this, L.T("Choose a year.", "Elige un año."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (NewTagBox.Text.Trim().Length > 0) AddTag(); // etiqueta escrita pero sin pulsar "Crear"

        SelectedYear = y;
        SelectedTagIds = choices.Where(c => c.IsChecked).Select(c => c.FileTag.Id).ToList();
        DialogResult = true;
    }
}
