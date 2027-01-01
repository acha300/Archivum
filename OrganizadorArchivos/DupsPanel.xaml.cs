using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OrganizadorArchivos;

/// <summary>Panel «Duplicados»: grupos de archivos repetidos o parecidos, para elegir cuál conservar.</summary>
public partial class DupsPanel : UserControl
{
    const int MaxGroupsShown = 200;

    LibraryService? svc;
    bool loadingLevel;

    public event Action? CloseRequested;
    /// <summary>Cambió algo que afecta los grupos (nivel o descartes): la ventana actualiza el número de «Duplicados».</summary>
    public event Action<int>? Changed;
    /// <summary>Conservar el primero y enviar los demás a la papelera (la ventana principal lo hace; el panel actualiza solo ese grupo).</summary>
    public event Action<FileEntry, List<FileEntry>>? TrashRequested;
    /// <summary>Poner (true) o quitar una etiqueta a un archivo (lo hace y lo guarda la ventana principal).</summary>
    public event Action<FileEntry, FileTag, bool>? TagRequested;

    public DupsPanel()
    {
        InitializeComponent();
        loadingLevel = true;
        var level = AppConfig.Load().DupLevel;
        (level == 0 ? LevelStrict : level == 2 ? LevelWide : LevelNormal).IsChecked = true;
        loadingLevel = false;
    }

    public void Bind(LibraryService s)
    {
        svc = s;
        allGroups = new();
        shown.Clear();
        rows.Clear();
        thumbQueue.Clear();
    }

    int Level => LevelStrict.IsChecked == true ? 0 : LevelWide.IsChecked == true ? 2 : 1;

    void Level_Checked(object sender, RoutedEventArgs e)
    {
        if (loadingLevel) return;
        var cfg = AppConfig.Load();
        cfg.DupLevel = Level;
        try { cfg.Save(); } catch { /* no es grave */ }
        Rebuild();
    }

    // ---------- Estado del análisis ----------

    bool scanning;
    int scanDone, scanTotal;

    /// <summary>Lo llama la ventana principal mientras calcula los hashes en segundo plano.</summary>
    public void SetScan(bool running, int done, int total)
    {
        scanning = running;
        scanDone = done;
        scanTotal = total;
        UpdateScanText();
    }

    void UpdateScanText()
    {
        if (scanning && scanTotal > 0)
        {
            ScanText.Text = L.T($"Analyzing files: {scanDone:N0} of {scanTotal:N0}… (you can keep using the app)", $"Analizando archivos: {scanDone:N0} de {scanTotal:N0}… (puedes seguir usando la app)");
            ScanBar.Visibility = Visibility.Visible;
            ScanBar.Maximum = scanTotal;
            ScanBar.Value = scanDone;
        }
        else if (scanning)
        {
            ScanText.Text = L.T("Checking files…", "Revisando archivos…");
            ScanBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            ScanText.Text = L.T("Exact: same content (SHA-256). Similar: images that look almost the same.", "Exactos: mismo contenido (SHA-256). Parecidos: imágenes que se ven casi iguales.");
            ScanBar.Visibility = Visibility.Collapsed;
        }
    }

    // ---------- Grupos ----------

    /// <summary>Todos los grupos (los que se muestran son los primeros <see cref="MaxGroupsShown"/>).</summary>
    List<DupGroup> allGroups = new();
    /// <summary>Grupos que se muestran. Al descartar o resolver se cambia solo el afectado.</summary>
    readonly List<GroupVM> shown = new();
    /// <summary>Lo mismo, fila por fila: el título de cada grupo y después sus archivos.</summary>
    System.Collections.ObjectModel.ObservableCollection<object> rows = new();

    static IEnumerable<object> RowsOf(GroupVM g) => g.Files.Prepend<object>(g);

    ScrollViewer? GroupScroll => GroupList.Template?.FindName("Scroll", GroupList) as ScrollViewer;

    /// <summary>Desplaza la lista con las flechas (+1 abajo, -1 arriba).</summary>
    public void ScrollLines(int dir) => GroupScroll?.ScrollToVerticalOffset(GroupScroll.VerticalOffset + dir * 48);

    /// <summary>
    /// Vuelve a armar todos los grupos (al abrir el panel, al cambiar el nivel o cuando el análisis encontró algo nuevo).
    /// Conserva lo que el usuario marcó y las miniaturas ya cargadas.
    /// </summary>
    public void Rebuild()
    {
        if (svc == null) return;
        var lib = svc;
        var old = shown.SelectMany(g => g.Files).GroupBy(f => f.Entry).ToDictionary(g => g.Key, g => g.First());

        allGroups = DupFinder.FindGroups(lib.Data.Files, DupFinder.MaxDistance(Level), lib.Data.DupIgnored);
        double offset = GroupScroll?.VerticalOffset ?? 0;
        shown.Clear();
        foreach (var g in allGroups.Take(MaxGroupsShown)) shown.Add(MakeGroupVM(g, old));
        GroupList.ItemsSource = rows = new(shown.SelectMany(RowsOf));
        if (offset > 0)
        {
            GroupList.UpdateLayout();
            GroupScroll?.ScrollToVerticalOffset(offset);
        }
        UpdateSummary();
    }

    /// <summary>
    /// Si el análisis no encontró nada nuevo, solo hace falta rearmar si algún archivo mostrado ya no existe
    /// (se borró desde el Explorador, por ejemplo).
    /// </summary>
    public void RefreshIfStale()
    {
        if (svc == null || shown.Count == 0) return;
        var alive = svc.Data.Files.ToHashSet();
        if (shown.Any(g => g.Files.Any(f => !alive.Contains(f.Entry)))) { Rebuild(); return; }
        foreach (var f in shown.SelectMany(g => g.Files)) f.Tags = TagsOf(f.Entry); // pudieron cambiar
    }

    List<FileTag> TagsOf(FileEntry e) => svc!.Data.Tags.Where(t => e.TagIds.Contains(t.Id)).OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Tarjeta de un grupo; reutiliza las filas que ya existían (con su miniatura y la marca de «conservar»).</summary>
    GroupVM MakeGroupVM(DupGroup g, Dictionary<FileEntry, FileVM>? reuse)
    {
        var lib = svc!;
        var files = g.Files
            .OrderBy(f => f.Archived)                // primero los activos
            .ThenByDescending(f => f.HashSize)       // el de más calidad (más grande) primero
            .ThenBy(f => f.AddedAt)
            .Select(f => reuse != null && reuse.TryGetValue(f, out var vm) ? vm : new FileVM(f, lib.FullPath(f), EnqueueThumb))
            .ToList();
        var keep = files.FirstOrDefault(f => f.Keep) ?? files[0];
        foreach (var f in files)
        {
            f.IsLast = f == files[^1];
            f.Keep = f == keep;
            f.Tags = TagsOf(f.Entry);
        }
        return new GroupVM(g, files);
    }

    /// <summary>
    /// Cambió un solo grupo: se vuelve a agrupar solo lo que quedó de él (puede quedar en nada, en uno o
    /// partirse en varios) sin tocar el resto ni volver a comparar toda la biblioteca.
    /// </summary>
    void Regroup(GroupVM g, List<FileVM> remaining)
    {
        if (svc == null) return;
        var parts = remaining.Count < 2 ? new List<DupGroup>()
            : DupFinder.FindGroups(remaining.Select(f => f.Entry), DupFinder.MaxDistance(Level), svc.Data.DupIgnored);

        int ai = allGroups.IndexOf(g.Source);
        if (ai >= 0) { allGroups.RemoveAt(ai); allGroups.InsertRange(ai, parts); }

        int si = shown.IndexOf(g);
        if (si >= 0)
        {
            shown.RemoveAt(si);
            int ri = rows.IndexOf(g);
            for (int n = g.Files.Count; n >= 0; n--) rows.RemoveAt(ri + n);
            var reuse = remaining.ToDictionary(f => f.Entry);
            foreach (var part in parts)
            {
                var vm = MakeGroupVM(part, reuse);
                shown.Insert(si++, vm);
                foreach (var row in RowsOf(vm)) rows.Insert(ri++, row);
            }
        }

        // Si había grupos sin mostrar (más de 200), sube el siguiente
        if (shown.Count < MaxGroupsShown && allGroups.Count > shown.Count)
        {
            var visible = shown.Select(v => v.Source).ToHashSet();
            foreach (var next in allGroups.Where(x => !visible.Contains(x)).Take(MaxGroupsShown - shown.Count))
            {
                var vm = MakeGroupVM(next, null);
                shown.Add(vm);
                foreach (var row in RowsOf(vm)) rows.Add(row);
            }
        }
        UpdateSummary();
    }

    /// <summary>Resumen de arriba y número de la barra lateral (se calcula con los grupos ya armados).</summary>
    void UpdateSummary()
    {
        var groups = allGroups;
        long wasted = groups.Sum(g => g.Files.Sum(f => f.HashSize) - g.Files.Max(f => f.HashSize));
        int extra = groups.Sum(g => g.Files.Count - 1);
        int exact = groups.Count(g => g.Exact);
        SummaryText.Text = groups.Count == 0 ? L.T("No duplicates", "No hay duplicados")
            : L.T($"{groups.Count:N0} {(groups.Count == 1 ? "group" : "groups")} ", $"{groups.Count:N0} {(groups.Count == 1 ? "grupo" : "grupos")} ") +
              L.T($"({exact:N0} exact, {groups.Count - exact:N0} similar) · ", $"({exact:N0} {(exact == 1 ? "exacto" : "exactos")}, {groups.Count - exact:N0} {(groups.Count - exact == 1 ? "parecido" : "parecidos")}) · ") +
              L.T($"{extra:N0} extra {(extra == 1 ? "file" : "files")} · {FileVM.FormatBytes(wasted)} can be freed", $"{extra:N0} {(extra == 1 ? "archivo de más" : "archivos de más")} · {FileVM.FormatBytes(wasted)} se pueden liberar");
        EmptyText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = scanning
            ? L.T("Files are still being analyzed; groups will appear as they are found.", "Todavía se están analizando los archivos; los grupos irán apareciendo.")
            : L.T("No repeated files or similar images were found.", "No se encontraron archivos repetidos ni imágenes parecidas.");
        MoreText.Visibility = groups.Count > MaxGroupsShown ? Visibility.Visible : Visibility.Collapsed;
        MoreText.Text = L.T($"Showing the first {MaxGroupsShown} of {groups.Count:N0} groups. Resolve these to see the rest.", $"Se muestran los primeros {MaxGroupsShown} grupos de {groups.Count:N0}. Resuelve estos para ver los demás.");
        int ignored = svc?.Data.DupIgnored.Count ?? 0;
        ResetIgnoredButton.Visibility = ignored > 0 ? Visibility.Visible : Visibility.Collapsed;
        ResetIgnoredButton.Content = L.T($"Reset dismissed ({ignored:N0} {(ignored == 1 ? "pair" : "pairs")})", $"Restablecer descartados ({ignored:N0} {(ignored == 1 ? "par" : "pares")})");
        UpdateScanText();
        Changed?.Invoke(extra);
    }

    // ---------- Miniaturas: una cola, de a una en segundo plano (solo las de las filas que se llegan a ver) ----------

    readonly Queue<FileVM> thumbQueue = new();
    bool thumbsRunning;

    void EnqueueThumb(FileVM f)
    {
        thumbQueue.Enqueue(f);
        if (!thumbsRunning) LoadThumbs();
    }

    async void LoadThumbs()
    {
        thumbsRunning = true;
        try
        {
            while (thumbQueue.Count > 0)
            {
                var f = thumbQueue.Dequeue();
                if (f.Thumb != null) continue;
                var path = f.Path;
                if (MediaViewer.GetKind(path) is MediaKind.Blend or MediaKind.Model3D) continue; // solo el ícono
                var (key, saved) = await Task.Run(() =>
                {
                    var k = PreviewCache.Key(path, 112, "dup");
                    return (k, PreviewCache.Get(k));
                });
                if (saved is { } cached) { f.Thumb = cached; continue; }
                using (DupFinder.Hold())
                {
                    var thumb = await Task.Run(() => LoadThumb(path));
                    PreviewCache.Put(key, thumb as BitmapSource);
                    f.Thumb = thumb;
                }
            }
        }
        finally { thumbsRunning = false; }
    }

    static ImageSource? LoadThumb(string path)
    {
        try
        {
            if (DupFinder.IsImage(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 112;
                bmp.StreamSource = fs;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            return DocFile.LoadThumbnail(path, 112);
        }
        catch { return null; }
    }

    // ---------- Acciones ----------

    void Resolve_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not GroupVM g || svc == null) return;
        var keep = g.Files.FirstOrDefault(f => f.Keep);
        if (keep == null) return;
        var trash = g.Files.Where(f => f != keep).ToList();
        if (trash.Count == 0) return;

        var list = string.Join("\n", trash.Take(10).Select(f => "• " + f.RelPath)) +
                   (trash.Count > 10 ? L.T($"\n… and {trash.Count - 10} more", $"\n… y {trash.Count - 10} más") : "");
        var msg = L.T($"“{keep.RelPath}” will be kept.\n\n", $"Se conservará «{keep.RelPath}».\n\n") +
                  L.T($"{(trash.Count == 1 ? "This file" : $"These {trash.Count} files")} will be sent to the Windows Recycle Bin:\n{list}", $"{(trash.Count == 1 ? "Este archivo se enviará" : $"Estos {trash.Count} archivos se enviarán")} a la papelera de reciclaje de Windows:\n{list}");
        var tagsById = svc.Data.Tags.ToDictionary(t => t.Id);
        var moved = TagRules.Merge(keep.Entry.TagIds, trash.SelectMany(f => f.Entry.TagIds), tagsById).Except(keep.Entry.TagIds)
            .Where(tagsById.ContainsKey).Select(id => tagsById[id].Label).ToList();
        if (moved.Count > 0)
            msg += L.T($"\n\nThe file you keep will also get these tags: {string.Join(", ", moved)}.", $"\n\nEl archivo que conservas recibirá también estas etiquetas: {string.Join(", ", moved)}.");
        if (!g.Exact)
            msg += L.T("\n\nThese images are similar, not identical: check that they really are the same one.", "\n\nSon imágenes parecidas, no idénticas: revisa que de verdad sean la misma.");
        if (AppDialog.Show(Window.GetWindow(this), msg, L.T("Resolve duplicates", "Resolver duplicados"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                L.T("Send to Recycle Bin", "Enviar a la papelera"), L.T("Cancel", "Cancelar")) != MessageBoxResult.Yes) return;

        TrashRequested?.Invoke(keep.Entry, trash.Select(f => f.Entry).ToList());
        // Lo que no se pudo borrar sigue en la biblioteca: se reagrupa solo eso
        var alive = svc.Data.Files.ToHashSet();
        Regroup(g, g.Files.Where(f => alive.Contains(f.Entry)).ToList());
    }

    /// <summary>«No son duplicados»: ningún par del grupo se vuelve a juntar.</summary>
    void NotDuplicates_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not GroupVM g) return;
        var fs = g.Files.Select(f => f.Entry).ToList();
        for (int a = 0; a < fs.Count; a++)
            for (int b = a + 1; b < fs.Count; b++)
                Ignore(fs[a], fs[b]);
        SaveIgnored();
        Regroup(g, new List<FileVM>());
    }

    /// <summary>Quitar un archivo del grupo: deja de considerarse duplicado de los demás.</summary>
    void RemoveFromGroup_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FileVM f) return;
        var g = shown.FirstOrDefault(x => x.Files.Contains(f));
        if (g == null) return;
        foreach (var other in g.Files.Where(o => o != f)) Ignore(f.Entry, other.Entry);
        SaveIgnored();
        Regroup(g, g.Files.Where(o => o != f).ToList());
    }

    void ResetIgnored_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        if (AppDialog.Show(Window.GetWindow(this), L.T("Show again all the files you marked as “not duplicates”?", "¿Volver a mostrar todos los archivos que marcaste como «no son duplicados»?"),
                L.T("Duplicates", "Duplicados"), MessageBoxButton.YesNo, MessageBoxImage.Question, L.T("Reset", "Restablecer"), L.T("Cancel", "Cancelar")) != MessageBoxResult.Yes) return;
        svc.Data.DupIgnored.Clear();
        SaveIgnored();
        Rebuild(); // aquí sí cambia todo
    }

    void Ignore(FileEntry a, FileEntry b)
    {
        var key = DupFinder.PairKey(a.Id, b.Id);
        if (svc != null && !svc.Data.DupIgnored.Contains(key)) svc.Data.DupIgnored.Add(key);
    }

    void SaveIgnored()
    {
        if (svc == null) return;
        try { svc.Save(); }
        catch (Exception ex)
        {
            AppDialog.Show(Window.GetWindow(this), L.T($"The changes could not be saved.\n\n{ex.Explain()}", $"No se pudieron guardar los cambios.\n\n{ex.Explain()}"), "Archivum",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
    void Row_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FileVM f) return;
        if (e.ClickCount == 2) { OpenPath(f.Path); return; }
        KeepOnly(f);
    }

    void Keep_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FileVM f) KeepOnly(f);
    }

    /// <summary>Marca este archivo para conservarlo y desmarca los demás de su grupo (estén o no a la vista).</summary>
    void KeepOnly(FileVM f)
    {
        if (shown.FirstOrDefault(g => g.Files.Contains(f)) is not { } group) return;
        foreach (var other in group.Files) other.Keep = other == f;
    }

    /// <summary>Menú con todas las etiquetas: cada clic pone o quita una, y queda abierto para marcar varias.</summary>
    void Tags_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FileVM f } button || svc == null) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var items = new List<(MenuItem Item, FileTag Tag)>();

        void UpdateItems()
        {
            var current = TagsOf(f.Entry);
            foreach (var (item, tag) in items)
            {
                item.IsChecked = f.Entry.TagIds.Contains(tag.Id);
                item.IsEnabled = TagRules.CanToggle(current, tag, !MainWindow.IsNewFile(f.Entry));
            }
        }

        foreach (var tag in svc.Data.Tags.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new MenuItem
            {
                Header = tag.Label,
                StaysOpenOnClick = true,
                Icon = new System.Windows.Shapes.Ellipse { Width = 14, Height = 14, Fill = tag.Brush },
            };
            item.Click += (_, _) =>
            {
                SetTag(f, tag, !f.Entry.TagIds.Contains(tag.Id));
                UpdateItems();
            };
            items.Add((item, tag));
            menu.Items.Add(item);
        }
        UpdateItems();

        if (items.Count > 0) menu.Items.Add(new Separator());
        var add = new MenuItem
        {
            Header = L.T("New tag...", "Nueva etiqueta..."),
            Icon = new TextBlock { Text = "\uE710", Style = (Style)FindResource("MenuGlyph") },
        };
        add.Click += (_, _) => NewTag(f);
        menu.Items.Add(add);
        menu.IsOpen = true;
    }

    void NewTag(FileVM f)
    {
        if (svc == null) return;
        var lib = svc;
        // Si ya existe una con ese nombre se usa esa
        var dlg = RenameWindow.ForNewTag(n => lib.Data.Tags.Any(t => t.IsNamed(n)) ? null : TagNames.Validate(n, lib.Data.Tags));
        dlg.Owner = Window.GetWindow(this);
        if (dlg.ShowDialog() != true) return;
        var tag = lib.Data.Tags.FirstOrDefault(t => t.IsNamed(dlg.NewName));
        if (tag == null) lib.Data.Tags.Add(tag = new FileTag { Name = dlg.NewName, Color = ColorUtil.NextColor(lib.Data.Tags.Count) });
        SetTag(f, tag, true);
    }

    void SetTag(FileVM f, FileTag tag, bool on)
    {
        TagRequested?.Invoke(f.Entry, tag, on);
        f.Tags = TagsOf(f.Entry);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FileVM f) OpenPath(f.Path);
    }

    void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FileVM f) return;
        try { Process.Start("explorer.exe", $"/select,\"{f.Path}\""); } catch { }
    }

    void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex)
        {
            AppDialog.Show(Window.GetWindow(this), L.T($"The file could not be opened.\n\n{ex.Explain()}", $"No se pudo abrir el archivo.\n\n{ex.Explain()}"), "Archivum",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void Back_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // ---------- Modelos de la vista ----------

    public class GroupVM
    {
        public GroupVM(DupGroup g, List<FileVM> files)
        {
            Source = g;
            Exact = g.Exact;
            Files = files;
            long size = files.Max(f => f.Entry.HashSize);
            Title = g.Exact ? L.T($"Exact copies · {files.Count} files", $"Copias exactas · {files.Count} archivos") : L.T($"Possible duplicate · {g.Similarity}% similar", $"Posible duplicado · parecido {g.Similarity}%");
            Subtitle = g.Exact
                ? L.T($"Same content · {FileVM.FormatBytes(size)} each", $"Mismo contenido · {FileVM.FormatBytes(size)} cada uno")
                : L.T($"{files.Count} images that look almost the same (size or quality may differ)", $"{files.Count} imágenes que se ven casi iguales (pueden tener distinto tamaño o calidad)");
            ResolveText = files.Count == 2 ? L.T("Send the other one to the Recycle Bin", "Enviar el otro a la papelera") : L.T($"Send the other {files.Count - 1} to the Recycle Bin", $"Enviar los otros {files.Count - 1} a la papelera");
            Glyph = g.Exact ? "" : "";
            GlyphBrush = g.Exact ? Brushes.IndianRed : (Brush)new SolidColorBrush(Color.FromRgb(0xB0, 0x8A, 0x5A));
        }
        public DupGroup Source { get; }
        public bool Exact { get; }
        public List<FileVM> Files { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public string ResolveText { get; }
        public string Glyph { get; }
        public Brush GlyphBrush { get; }
    }

    public class FileVM : INotifyPropertyChanged
    {
        readonly Action<FileVM> needThumb;
        bool thumbAsked;

        /// <param name="needThumb">Se llama una vez, cuando la fila se va a ver por primera vez.</param>
        public FileVM(FileEntry e, string path, Action<FileVM> needThumb)
        {
            this.needThumb = needThumb;
            Entry = e;
            Path = path;
            Name = System.IO.Path.GetFileName(e.FileName);
            RelPath = System.IO.Path.Combine(e.Year, e.FileName);
            Details = L.T($"{FormatBytes(e.HashSize)} · added {L.Day(e.AddedAt)}", $"{FormatBytes(e.HashSize)} · agregado el {e.AddedAt:d}");
        }
        public FileEntry Entry { get; }
        public string Path { get; }
        /// <summary>Ícono del tipo (se ve mientras carga la miniatura, o siempre en los modelos 3D).</summary>
        public string Icon => FileRow.IconFor(Path);
        public Brush IconBrush => FileRow.IconBrushFor(Path);
        bool isLast;
        /// <summary>Último del grupo: cierra la tarjeta por abajo.</summary>
        public bool IsLast
        {
            get => isLast;
            set { if (isLast == value) return; isLast = value; Notify(nameof(IsLast)); }
        }
        public string Name { get; }
        public string RelPath { get; }
        public string Details { get; }
        public bool IsArchived => Entry.Archived;
        public string StateText => Entry.Archived ? L.T("Archived", "Archivado") : L.T("Active", "Activo");

        IList<FileTag>? tags;
        /// <summary>Etiquetas del archivo (se actualizan al volver a abrir el panel).</summary>
        public IList<FileTag>? Tags
        {
            get => tags;
            set { tags = value; Notify(nameof(Tags)); }
        }

        bool keep;
        public bool Keep
        {
            get => keep;
            set { if (keep == value) return; keep = value; Notify(nameof(Keep)); }
        }

        ImageSource? thumb;
        public ImageSource? Thumb
        {
            get
            {
                if (!thumbAsked) { thumbAsked = true; needThumb(this); }
                return thumb;
            }
            set { thumb = value; Notify(nameof(Thumb)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        void Notify(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

        public static string FormatBytes(long b) =>
            b >= 1L << 30 ? $"{b / (double)(1L << 30):0.#} GB" :
            b >= 1L << 20 ? $"{b / (double)(1L << 20):0.#} MB" :
            b >= 1L << 10 ? $"{b / 1024.0:0} KB" : $"{b} B";
    }
}
