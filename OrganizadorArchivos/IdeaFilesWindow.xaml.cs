using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>Elegir archivos de la biblioteca para enlazarlos a una idea (con buscador).</summary>
public partial class IdeaFilesWindow : Window
{
    public sealed class Item : INotifyPropertyChanged
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string Where { get; init; }
        public required string Glyph { get; init; }
        public required Brush Brush { get; init; }
        /// <summary>Texto en el que se busca (nombre, carpeta, etiquetas y nota).</summary>
        public required string SearchText { get; init; }
        public bool CanPick { get; init; } = true;
        public string State => CanPick ? "" : L.T("already linked", "ya enlazado");

        bool isChecked;
        public bool IsChecked
        {
            get => isChecked || !CanPick; // los ya enlazados se ven marcados
            set
            {
                if (isChecked == value || !CanPick) return;
                isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
                Changed?.Invoke();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public Action? Changed;
    }

    readonly List<Item> items;

    /// <summary>Los Id de los archivos marcados (al pulsar «Enlazar»).</summary>
    public List<string> Chosen { get; private set; } = new();

    public IdeaFilesWindow(LibraryService svc, IdeaNode idea)
    {
        InitializeComponent();
        HeaderText.Text = L.T($"Link files to “{idea.Title}”", $"Enlazar archivos a «{idea.Title}»");
        var tags = svc.Data.Tags.ToDictionary(t => t.Id, t => t.Label);
        var linked = idea.Files.ToHashSet();
        // Primero lo más reciente; los ya enlazados se ven, pero no se pueden marcar
        items = svc.Data.Files
            .OrderByDescending(f => f.AddedAt)
            .Select(f =>
            {
                var path = svc.FullPath(f);
                var where = IdeasPanel.WhereText(f);
                var tagText = string.Join(" ", f.TagIds.Where(tags.ContainsKey).Select(id => tags[id]));
                return new Item
                {
                    Id = f.Id,
                    Name = System.IO.Path.GetFileName(f.FileName),
                    Where = where,
                    Glyph = FileRow.IconFor(path),
                    Brush = FileRow.IconBrushFor(path),
                    SearchText = $"{f.FileName} {f.Year} {tagText} {f.Note}",
                    CanPick = !linked.Contains(f.Id),
                };
            })
            .ToList();
        foreach (var i in items) i.Changed = UpdateCount;
        List.ItemsSource = items;
        if (items.Count == 0)
        {
            EmptyText.Text = L.T("Your library has no files yet.", "Tu biblioteca todavía no tiene archivos.");
            EmptyText.Visibility = Visibility.Visible;
        }
        UpdateCount();
        Loaded += (_, _) => SearchBox.Focus();
    }

    void UpdateCount()
    {
        int n = items.Count(i => i.CanPick && i.IsChecked);
        CountText.Text = n == 0 ? L.T("Nothing checked", "Nada marcado") : n == 1 ? L.T("1 file checked", "1 archivo marcado") : L.T($"{n} files checked", $"{n} archivos marcados");
        OkButton.Content = n > 0 ? L.T($"Link ({n})", $"Enlazar ({n})") : L.T("Link", "Enlazar");
        OkButton.IsEnabled = n > 0;
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = SearchBox.Text.Trim();
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(items);
        view.Filter = words.Length == 0 ? null : o => o is Item i && words.All(w => i.SearchText.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        bool none = items.Count > 0 && view.IsEmpty;
        EmptyText.Text = L.T("No file matches the search.", "Ningún archivo coincide con la búsqueda.");
        EmptyText.Visibility = none || items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0) EmptyText.Text = L.T("Your library has no files yet.", "Tu biblioteca todavía no tiene archivos.");
    }

    /// <summary>Flecha abajo desde el buscador: pasa a la lista.</summary>
    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || List.Items.Count == 0) return;
        List.SelectedIndex = Math.Max(0, List.SelectedIndex);
        (List.ItemContainerGenerator.ContainerFromIndex(List.SelectedIndex) as ListBoxItem)?.Focus();
        e.Handled = true;
    }

    /// <summary>Espacio: marca o desmarca el archivo elegido.</summary>
    void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || List.SelectedItem is not Item i) return;
        i.IsChecked = !i.IsChecked;
        e.Handled = true;
    }

    /// <summary>Clic en cualquier parte de la fila: marca o desmarca (la casilla ya lo hace sola).</summary>
    void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sender; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is ToggleButton) return;
        if ((sender as FrameworkElement)?.DataContext is Item i) i.IsChecked = !i.IsChecked;
    }

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        Chosen = items.Where(i => i.CanPick && i.IsChecked).Select(i => i.Id).ToList();
        DialogResult = Chosen.Count > 0;
    }
}
