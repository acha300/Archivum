using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OrganizadorArchivos;

/// <summary>
/// Panel de etiquetas (en lugar de la lista de archivos): burbujas arriba, etiquetas existentes
/// (crear / editar / eliminar) y abajo la configuración.
/// </summary>
public partial class TagsPanel : UserControl
{
    public record TagItem(FileTag Tag, int Count, bool IsSelected);

    LibraryService? svc;
    FileTag? selected;
    string selectedColor = ColorUtil.Palette[0];

    /// <summary>Se cambiaron las etiquetas: hay que guardar y refrescar.</summary>
    public event Action? Changed;
    /// <summary>Volver a la lista de archivos.</summary>
    public event Action? CloseRequested;
    /// <summary>Ver los archivos que tienen esta etiqueta.</summary>
    public event Action<FileTag>? ShowFilesRequested;

    public TagsPanel()
    {
        InitializeComponent();
        Palette.ItemsSource = ColorUtil.AllColors.Select(h => new PaletteColor(h)).ToList();
        loadingView = true;
        if (AppConfig.Load().TagsPie) ViewPie.IsChecked = true;
        loadingView = false;
        ApplyViewMode();
        Bubbles.BubbleClicked += t => Select(t);
        Bubbles.BubbleDoubleClicked += t => ShowFilesRequested?.Invoke(t);
        // Al abrir el panel: las etiquetas creadas mientras estaba cerrado caen desde arriba
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(() => Sync(opening: true), System.Windows.Threading.DispatcherPriority.Loaded);
        };
    }

    public void Bind(LibraryService service)
    {
        svc = service;
        selected = null;
        Editor.Visibility = Visibility.Collapsed;
        Bubbles.Clear();
        Sync();
    }

    List<(FileTag Tag, int Count)> Items() => svc == null ? new() :
        svc.Data.Tags
            .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => (t, svc.CountFilesWithTag(t)))
            .ToList();

    /// <summary>Vuelve a leer las etiquetas (después de crear, borrar o etiquetar archivos).</summary>
    public void Sync() => Sync(opening: false);

    void Sync(bool opening)
    {
        if (svc == null) return;
        var items = Items();
        if (selected != null)
        {
            var id = selected.Id;
            selected = svc.Data.Tags.FirstOrDefault(t => t.Id == id);
            if (selected == null) CloseEditor();
        }

        if (!IsVisible) return; // las burbujas se ponen al día cuando se abra el panel
        TagList.ItemsSource = items.Select(i => new TagItem(i.Tag, i.Count, i.Tag == selected)).ToList();
        CountText.Text = items.Count == 1 ? L.T("1 tag", "1 etiqueta") : L.T($"{items.Count} tags", $"{items.Count} etiquetas");
        int unused = svc.UnusedTags().Count;
        CleanButton.Content = L.T($"Clean up unused ({unused})", $"Limpiar sin uso ({unused})");
        CleanButton.Visibility = unused > 0 ? Visibility.Visible : Visibility.Collapsed;
        Bubbles.SetTags(items, newOnesFall: opening);
        Bubbles.Highlight = selected;
    }

    void Select(FileTag? tag)
    {
        if (tag == null) { CloseEditor(); return; }
        selected = tag;
        EditorTitle.Text = L.T($"Edit “{tag.Label}”", $"Editar «{tag.Name}»");
        NameBox.Text = tag.Label;
        SetColor(tag.Color);
        // «carpeta» y «Favorito» son etiquetas base: solo se les puede cambiar el color
        bool isBase = tag.IsBase;
        NameBox.IsEnabled = !isBase;
        DeleteButton.Visibility = isBase ? Visibility.Collapsed : Visibility.Visible;
        MergeRow.Visibility = isBase ? Visibility.Collapsed : Visibility.Visible;
        BaseNote.Visibility = isBase ? Visibility.Visible : Visibility.Collapsed;
        MergeTarget.ItemsSource = svc?.Data.Tags
            .Where(t => t != tag && !t.IsBase)
            .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        MergeTarget.SelectedItem = null;
        Editor.Visibility = Visibility.Visible;
        Bubbles.Highlight = tag;
        RefreshList();
        Editor.BringIntoView();
    }

    void CloseEditor()
    {
        selected = null;
        Editor.Visibility = Visibility.Collapsed;
        Bubbles.Highlight = null;
        RefreshList();
    }

    void RefreshList()
    {
        if (TagList.ItemsSource is IEnumerable<TagItem> rows)
            TagList.ItemsSource = rows.Select(r => r with { IsSelected = r.Tag == selected }).ToList();
    }

    void SetColor(string hex)
    {
        selectedColor = hex;
        ColorPreview.Fill = ColorUtil.ToBrush(hex);
    }

    Window? Owner => Window.GetWindow(this);

    // ---------- Vista: burbujas o pastel ----------

    bool loadingView;

    void ViewMode_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || ViewPie == null) return;
        ApplyViewMode();
        if (loadingView) return;
        var cfg = AppConfig.Load();
        cfg.TagsPie = ViewPie.IsChecked == true;
        try { cfg.Save(); } catch { /* no es grave si no se guarda */ }
    }

    void ApplyViewMode()
    {
        bool pie = ViewPie.IsChecked == true;
        Bubbles.PieMode = pie;
        HintText.Text = pie
            ? L.T("How many items each tag has. Click to edit it, double-click to see its files.", "Cuántos elementos tiene cada etiqueta. Clic para editarla, doble clic para ver sus archivos.")
            : L.T("Drag and throw the bubbles. Click to edit a tag, double-click to see its files.", "Arrastra y lanza las burbujas. Clic para editarla, doble clic para ver sus archivos.");
    }

    // ---------- Eventos ----------

    void Back_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    void TagItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileTag tag }) Select(tag == selected ? null : tag);
    }

    void CloseEditor_Click(object sender, RoutedEventArgs e) => CloseEditor();

    void Color_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex }) SetColor(hex);
    }

    /// <summary>Desplaza el panel con las flechas (+1 abajo, -1 arriba).</summary>
    public void ScrollLines(int dir) => TagScroll.ScrollToVerticalOffset(TagScroll.VerticalOffset + dir * 48);

    void NewTagBox_TextChanged(object sender, TextChangedEventArgs e) =>
        NewTagHint.Visibility = NewTagBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void NewTagBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { NewTagBox.Clear(); e.Handled = true; return; }
        if (e.Key != Key.Enter || svc == null) return;
        e.Handled = true;
        var name = NewTagBox.Text.Trim();
        if (name.Length == 0) return;

        var tag = svc.Data.Tags.FirstOrDefault(t => t.IsNamed(name));
        if (tag == null)
        {
            if (TagNames.Validate(name, svc.Data.Tags) is string problem)
            {
                AppDialog.Show(Owner, problem, L.T("New tag", "Nueva etiqueta"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            tag = new FileTag { Name = name, Color = ColorUtil.NextColor(svc.Data.Tags.Count) };
            svc.Data.Tags.Add(tag);
            NewTagBox.Clear();
            Changed?.Invoke(); // aparece una burbuja nueva en el centro
        }
        else NewTagBox.Clear();
        Select(tag);
        NewTagBox.Focus();
    }

    void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Save_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { CloseEditor(); e.Handled = true; }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || selected == null) return;
        var name = selected.IsBase ? selected.Name : NameBox.Text.Trim(); // las etiquetas base no se renombran
        if (name != selected.Name && TagNames.Validate(name, svc.Data.Tags, selected) is string problem)
        {
            AppDialog.Show(Owner, problem, L.T("Tags", "Etiquetas"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        // Renombrar a «carpeta» o «Favorito» la convertiría en una etiqueta base
        if (!selected.IsBase && name != selected.Name && FileTag.IsBaseName(name))
        {
            AppDialog.Show(Owner, L.T($"“{name}” is the name of a built-in tag; choose another.", $"«{name}» es el nombre de una etiqueta base; elige otro."), L.T("Tags", "Etiquetas"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        selected.Name = name;
        selected.Color = selectedColor;
        EditorTitle.Text = L.T($"Edit “{selected.Label}”", $"Editar «{name}»");
        Changed?.Invoke();
    }

    void ShowFiles_Click(object sender, RoutedEventArgs e)
    {
        if (selected != null) ShowFilesRequested?.Invoke(selected);
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || selected is not FileTag tag || tag.IsBase) return;
        int count = svc.CountFilesWithTag(tag);
        var msg = count == 0
            ? L.T($"Delete the tag “{tag.Name}”?", $"¿Eliminar la etiqueta «{tag.Name}»?")
            : L.T($"Delete the tag “{tag.Name}”?\nIt will be removed from {count} file(s) or folder(s). The files are NOT deleted.", $"¿Eliminar la etiqueta «{tag.Name}»?\nSe quitará de {count} archivo(s) o carpeta(s). Los archivos NO se borran.");
        if (AppDialog.Show(Owner, msg, L.T("Delete tag", "Eliminar etiqueta"), MessageBoxButton.YesNo, MessageBoxImage.Warning, L.T("Delete", "Eliminar"), L.T("Cancel", "Cancelar"))
            != MessageBoxResult.Yes) return;
        svc.DeleteTag(tag);
        CloseEditor();
        Changed?.Invoke();
    }

    void Merge_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || selected is not FileTag source || source.IsBase) return;
        if (MergeTarget.SelectedItem is not FileTag target)
        {
            AppDialog.Show(Owner, L.T("Choose which tag to merge it into.", "Elige con qué etiqueta fusionarla."), L.T("Merge", "Fusionar"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        int count = svc.CountFilesWithTag(source);
        var msg = L.T($"Merge “{source.Name}” into “{target.Name}”?\n\n", $"¿Fusionar «{source.Name}» en «{target.Name}»?\n\n")
            + (count == 0 ? L.T("No file uses it.", "Ningún archivo la usa.") : L.T($"{count} file(s) or folder(s) will get “{target.Name}”.", $"{count} archivo(s) o carpeta(s) pasarán a tener «{target.Name}»."))
            + L.T($"\n“{source.Name}” will be deleted.", $"\n«{source.Name}» se eliminará.");
        if (AppDialog.Show(Owner, msg, L.T("Merge tags", "Fusionar etiquetas"), MessageBoxButton.YesNo, MessageBoxImage.Question, L.T("Merge", "Fusionar"), L.T("Cancel", "Cancelar"))
            != MessageBoxResult.Yes) return;
        svc.MergeTag(source, target);
        Select(target);
        Changed?.Invoke();
    }

    void CleanUnused_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var unused = svc.UnusedTags().OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (unused.Count == 0) return;
        var names = string.Join("\n", unused.Take(12).Select(t => "• " + t.Name))
            + (unused.Count > 12 ? L.T($"\n… and {unused.Count - 12} more", $"\n… y {unused.Count - 12} más") : "");
        var msg = (unused.Count == 1 ? L.T("No file uses this tag:", "Esta etiqueta no la usa ningún archivo:") : L.T($"No file uses these {unused.Count} tags:", $"Estas {unused.Count} etiquetas no las usa ningún archivo:"))
            + L.T($"\n\n{names}\n\nDelete them?", $"\n\n{names}\n\n¿Eliminarlas?");
        if (AppDialog.Show(Owner, msg, L.T("Clean up unused tags", "Limpiar etiquetas sin uso"), MessageBoxButton.YesNo, MessageBoxImage.Warning, L.T("Delete", "Eliminar"), L.T("Cancel", "Cancelar"))
            != MessageBoxResult.Yes) return;
        foreach (var t in unused) svc.DeleteTag(t);
        if (selected != null && unused.Contains(selected)) CloseEditor();
        Changed?.Invoke();
    }
}