using System.Windows.Controls.Primitives;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace OrganizadorArchivos;

public partial class MainWindow : Window
{
    LibraryService? svc;
    List<TagChoice> tagFilters = new();

    public MainWindow()
    {
        Theme.Apply(AppConfig.Load().DarkMode); // antes de mostrar la ventana, para que no parpadee
        InitializeComponent();
        // Siempre abre maximizada (al restaurar vuelve al tamaño normal, centrada)
        WindowState = WindowState.Maximized;
        Window_StateChanged(this, EventArgs.Empty);
        TagsView.Changed += SaveAndRefresh;
        TagsView.CloseRequested += ShowFiles;
        TagsView.ShowFilesRequested += ShowFilesWithTag;
        DupsView.CloseRequested += ShowFiles;
        DupsView.TrashRequested += TrashDuplicates;
        DupsView.TagRequested += TagDuplicate;
        DupsView.Changed += SetDupsBadge;
        IdeasView.CloseRequested += ShowFiles;
        IdeasView.OpenFileRequested += OpenIdeaFile;
        IdeasView.ShowFileRequested += id => RevealFile(id);
        IdeasView.FileSelected += PreviewIdeaFile;
        IdeasView.LinksChanged += UpdateFileIdeas;
        IdeasView.Inertia = AppConfig.Load().IdeasInertia;
        DarkModeItem.IsChecked = Theme.Current.IsDark;
        Loaded += (_, _) => Init();
        Closed += (_, _) => { if (reopen) Reopen(); EnsureExit(); };
    }

    /// <summary>
    /// Reparte el ancho de la lista entre las columnas: las fijas (Agregado, Tamaño) quedan igual
    /// y el espacio sobrante va a Nombre, Carpeta, Subcarpeta y sobre todo a Etiquetas, para que con la ventana
    /// grande se vean las etiquetas con nombre y con la ventana chica pasen a círculos.
    /// </summary>
    void FileList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        // Ancho mínimo de cada columna y qué parte del sobrante recibe
        (GridViewColumn col, double min, double share)[] cols =
        {
            (ColName, 220, 0.30), (ColYear, 90, 0.10), (ColFolder, 90, 0.13),
            (ColTags, 150, 0.47), (ColDate, 136, 0), (ColSize, 76, 0),
        };
        double available = FileList.ActualWidth - 26; // barra de desplazamiento y márgenes de la fila
        double minTotal = cols.Sum(c => c.min);
        double extra = available - minTotal;
        foreach (var (col, min, share) in cols)
            col.Width = extra >= 0 ? Math.Floor(min + extra * share) : Math.Max(30, Math.Floor(min * available / minTotal));
    }

    /// <summary>Esquinas redondeadas de la vista previa (recorta la imagen al tamaño del recuadro).</summary>
    void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e) =>
        PreviewHost.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize), 10, 10);

    // ---------- Barra de la ventana (propia, integrada al encabezado) ----------

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    void Window_StateChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        // Maximizada, Windows deja la ventana un poco más grande que la pantalla: se compensa con un margen
        var b = SystemParameters.WindowNonClientFrameThickness;
        RootGrid.Margin = max ? new Thickness(b.Left, b.Left, b.Right, b.Bottom) : new Thickness(0);
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? L.T("Restore", "Restaurar") : L.T("Maximize", "Maximizar");
    }

    // ---------- Ajustes ----------

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        // El menú se abre hacia arriba, pegado al botón
        SettingsMenu.PlacementTarget = SettingsButton;
        DarkModeItem.IsChecked = Theme.Current.IsDark;
        SuggestItem.IsChecked = suggestionsOn;
        InertiaItem.IsChecked = IdeasView.Inertia;
        LanguageItem.InputGestureText = L.T("English", "Español"); // el actual, a la derecha
        EnglishItem.IsChecked = !L.Spanish; // solo el elegido lleva ✓
        SpanishItem.IsChecked = L.Spanish;
        SettingsMenu.IsOpen = true;
    }

    void DarkMode_Click(object sender, RoutedEventArgs e)
    {
        Theme.Apply(DarkModeItem.IsChecked);
        var cfg = AppConfig.Load();
        cfg.DarkMode = DarkModeItem.IsChecked;
        try { cfg.Save(); } catch { /* no es grave si no se guarda */ }
    }

    /// <summary>Etiquetas sugeridas por tipo de archivo: encendidas o apagadas (se guarda en la configuración).</summary>
    bool suggestionsOn = AppConfig.Load().TagSuggestions;

    void InertiaItem_Click(object sender, RoutedEventArgs e)
    {
        IdeasView.Inertia = InertiaItem.IsChecked;
        var cfg = AppConfig.Load();
        cfg.IdeasInertia = IdeasView.Inertia;
        try { cfg.Save(); } catch { /* no es grave si no se guarda */ }
    }

    void SuggestItem_Click(object sender, RoutedEventArgs e)
    {
        suggestionsOn = SuggestItem.IsChecked;
        var cfg = AppConfig.Load();
        cfg.TagSuggestions = suggestionsOn;
        try { cfg.Save(); } catch { /* no es grave si no se guarda */ }
        UpdateSuggestions(SelectedRows());
        StatusText.Text = suggestionsOn ? L.T("Suggested tags turned on.", "Etiquetas sugeridas activadas.") : L.T("Suggested tags turned off.", "Etiquetas sugeridas desactivadas.");
    }

    // ---------- Idioma ----------

    bool reopen;

    void English_Click(object sender, RoutedEventArgs e) => SetLanguage("en");
    void Spanish_Click(object sender, RoutedEventArgs e) => SetLanguage("es");

    /// <summary>Guarda el idioma y vuelve a abrir la app: los textos se leen una sola vez, al abrir.</summary>
    void SetLanguage(string language)
    {
        if ((language == "es") == L.Spanish || isCopying) return;
        var cfg = AppConfig.Load();
        cfg.Language = language;
        try { cfg.Save(); }
        catch (Exception ex) { ShowError(L.T("The language could not be saved.", "No se pudo guardar el idioma."), ex); return; }
        reopen = true;
        Close();
    }

    /// <summary>Se llama con la ventana ya cerrada y todo guardado, para que no haya dos a la vez usando la biblioteca.</summary>
    static void Reopen()
    {
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }); }
        catch { /* si no se pudo, el idioma ya quedó guardado para la próxima vez */ }
    }

    // ---------- Inicio y carpeta principal ----------

    void Init()
    {
        PreviewCache.Maintain(); // caché junto al programa: mover la vieja de AppData y limpiar lo que sobra
        var saved = AppConfig.Load();
        var root = saved.RootFolder;
        bool exact = saved.RootIsExact;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            AppDialog.Show(this,
                L.T("Welcome!\n\nChoose the folder where your files will be stored: it can be one you already have or a new one, with any name you like.\n", "¡Bienvenido!\n\nElige la carpeta donde se guardarán tus archivos: puede ser una que ya tengas o una nueva, con el nombre que quieras.\n") +
                L.T("Inside it, files are organized in folders that you name yourself (for example, “Photos” or “Work”).", "Dentro se organizan en carpetas con el nombre que tú escribas (por ejemplo, «Fotos» o «Trabajo»)."),
                "Archivum", MessageBoxButton.OK, MessageBoxImage.Information);
            root = PickFolder(firstTime: true);
            if (root == null) { Close(); return; }
            exact = true;
        }
        OpenLibrary(root, exact);
        CheckPendingMove();
    }

    /// <summary>
    /// Elegir la carpeta principal: la propia carpeta elegida (con cualquier nombre) o una «Archivum» dentro de ella.
    /// Devuelve la ruta exacta, o null si se canceló. La primera vez, cancelar la pregunta vuelve a mostrar el selector.
    /// </summary>
    string? PickFolder(bool firstTime = false)
    {
        while (true)
        {
            var dlg = new OpenFolderDialog { Title = L.T("Choose the main folder", "Elige la carpeta principal") };
            if (dlg.ShowDialog(this) != true) return null;
            try
            {
                if (ResolveRoot(dlg.FolderName) is { } root) return root;
            }
            catch (Exception ex) { ShowError(L.T("That folder could not be used.", "No se pudo usar esa carpeta."), ex); }
            if (!firstTime) return null;
        }
    }

    string? ResolveRoot(string chosen)
    {
        const string name = LibraryService.ProjectFolderName;
        if (LibraryService.FindExisting(chosen) is { } existing) return existing;

        if (LibraryService.FindParentLibrary(chosen) is { } parent)
            return AppDialog.Show(this, L.T($"That folder is already part of this library:\n\n{parent}\n\nDo you want to open the library?", $"Esa carpeta ya es parte de esta biblioteca:\n\n{parent}\n\n¿Quieres abrir la biblioteca?"),
                L.T("Main folder", "Carpeta principal"), MessageBoxButton.YesNo, MessageBoxImage.Question, L.T("Open", "Abrir"), L.T("Cancel", "Cancelar")) == MessageBoxResult.Yes ? parent : null;

        var inside = Path.Combine(chosen, name);
        if (!LibraryService.CanUseDirectly(chosen))
            return AppDialog.Show(this, L.T($"{chosen}\n\nThis is a whole disk or a general Windows folder, so your files will go in a folder named “{name}” inside it.", $"{chosen}\n\nEs un disco entero o una carpeta general de Windows, así que tus archivos irán en una carpeta «{name}» dentro de ella."),
                L.T("Main folder", "Carpeta principal"), MessageBoxButton.OKCancel, MessageBoxImage.Information, L.T($"Create “{name}”", $"Crear «{name}»"), L.T("Cancel", "Cancelar")) == MessageBoxResult.OK ? inside : null;

        var note = Directory.EnumerateFileSystemEntries(chosen).Any()
            ? L.T("\n\nWhat is already there will not be moved or deleted. Its folders will appear in the app; loose files that are not in any folder will not, but you can add them whenever you want.", "\n\nLo que ya tiene no se mueve ni se borra. Sus carpetas aparecerán en la app; los archivos sueltos que no estén en ninguna carpeta no, pero puedes subirlos cuando quieras.")
            : "";
        return AppDialog.Show(this, L.T($"{chosen}\n\nUse this as the main folder, or create a folder named “{name}” inside it?{note}", $"{chosen}\n\n¿Usar esta carpeta como principal, o crear una carpeta «{name}» dentro de ella?{note}"),
                L.T("Main folder", "Carpeta principal"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question, L.T("Use this folder", "Usar esta carpeta"), L.T($"Create “{name}”", $"Crear «{name}»")) switch
        {
            MessageBoxResult.Yes => chosen,
            MessageBoxResult.No => inside,
            _ => null,
        };
    }

    void OpenLibrary(string root, bool exact = true)
    {
        Preview.Release();
        StopHashing();
        try
        {
            var s = new LibraryService(root, exact);
            s.Load();
            svc = s;
            var cfg = AppConfig.Load(); // conservar los ajustes (modo oscuro)
            cfg.RootFolder = s.Root;
            cfg.RootIsExact = true;
            cfg.Save();
        }
        catch (Exception ex)
        {
            ShowError(L.T("The folder could not be opened.", "No se pudo abrir la carpeta."), ex);
            return;
        }
        RootText.Text = svc.Root;
        WatchFolder(svc.Root);
        TagsView.Bind(svc);
        DupsView.Bind(svc);
        IdeasView.Bind(svc);
        tagFilters.Clear();
        ReloadSidebar();
        locYear = (YearList.SelectedItem as YearItem)?.Year;
        locPath = "";
        Refresh();
        UpdateDriveInfo();
        if (DupsView.Visibility == Visibility.Visible) DupsView.Rebuild(); // también actualiza el número
        else UpdateDupsBadge();
        StartHashing(); // duplicados: en segundo plano
    }

    // ---------- Cambios hechos desde el Explorador ----------

    FileSystemWatcher? watcher;
    System.Windows.Threading.DispatcherTimer? diskTimer;
    bool refreshingFromDisk;

    /// <summary>
    /// Vigila la carpeta principal: si copias, borras o renombras carpetas o archivos dentro de
    /// ella desde el Explorador, la lista se actualiza sola (sin cerrar la app).
    /// </summary>
    void WatchFolder(string root)
    {
        watcher?.Dispose();
        diskTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        diskTimer.Tick -= DiskTimer_Tick;
        diskTimer.Tick += DiskTimer_Tick;
        try
        {
            watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                InternalBufferSize = 64 * 1024,
            };
            FileSystemEventHandler changed = (_, e) => OnDiskChanged(e.FullPath);
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, e) => OnDiskChanged(e.FullPath);
            watcher.Error += (_, _) => OnDiskChanged(null); // demasiados cambios a la vez: revisar todo
            watcher.EnableRaisingEvents = true;
        }
        catch { watcher = null; /* sin vigilancia: se sigue pudiendo usar la app */ }
    }

    void OnDiskChanged(string? path)
    {
        // El archivo de datos de la propia app no cuenta
        if (path != null && Path.GetFileName(path).Equals(LibraryService.DataFileName, StringComparison.OrdinalIgnoreCase)) return;
        if (path != null && Path.GetFileName(path).EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return;
        // Tampoco los archivos sueltos de la carpeta principal (no son parte de la biblioteca)
        if (path != null && svc != null && !svc.AffectsLibrary(path)) return;
        // Se espera un momento a que termine de copiarse todo antes de actualizar
        Dispatcher.BeginInvoke(() => { diskTimer!.Stop(); diskTimer.Start(); });
    }

    void DiskTimer_Tick(object? sender, EventArgs e)
    {
        if (svc == null) { diskTimer!.Stop(); return; }
        if (isCopying || !IsEnabled) return; // la app está copiando: se reintenta en un momento
        diskTimer!.Stop();
        try { svc.Resync(); }
        catch { diskTimer.Start(); return; } // algo seguía en uso: reintentar
        var keys = SelectedRows().Select(StayKey).ToHashSet();
        refreshingFromDisk = true;
        try
        {
            ReloadSidebar();
            locYear = (YearList.SelectedItem as YearItem)?.Year ?? locYear;
            RefreshKeepingSelection(keys);
        }
        finally { refreshingFromDisk = false; }
        UpdateDriveInfo();
        StartHashing(); // lo copiado o cambiado desde el Explorador también se analiza
    }

    void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var root = PickFolder();
        if (root != null) OpenLibrary(root);
    }

    // ---------- Mover o copiar la carpeta principal ----------

    void MoveRoot_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || isCopying) return;
        var pending = AppConfig.Load().PendingMove;
        if (pending != null && MoveJournal.Load(pending) is { } j)
        {
            // Ya hay uno a medias: se retoma ese (o se deshace desde la ventana)
            RunMove(MoveRootWindow.Resume(j));
            return;
        }
        RunMove(new MoveRootWindow(svc.Root));
    }

    /// <summary>
    /// Muestra la ventana del traslado con la app bloqueada (no se puede subir, borrar, renombrar
    /// ni cambiar la carpeta mientras tanto) y, si terminó, abre la carpeta nueva.
    /// </summary>
    void RunMove(MoveRootWindow w)
    {
        SaveNote();
        IdeasView.Flush(); // las ideas viajan con la carpeta principal
        if (svc != null) { try { svc.Save(); } catch { } }
        StopHashing();
        Preview.Release();
        watcher?.Dispose(); // que los cambios en el disco no hagan revisar la carpeta a la mitad
        watcher = null;
        SetBusy(true, L.T("Transferring the main folder...", "Trasladando la carpeta principal..."));
        try
        {
            w.Owner = this;
            w.ShowDialog();
        }
        finally { SetBusy(false); }

        if (w.NewRoot != null) OpenLibrary(w.NewRoot);
        else if (svc != null) { WatchFolder(svc.Root); StartHashing(); }
        if (svc != null) StatusText.Text = w.NewRoot != null ? L.T($"Main folder: {svc.Root}", $"Carpeta principal: {svc.Root}") : StatusText.Text;
    }

    /// <summary>Al abrir la app: si quedó un traslado a medias, ofrecer retomarlo.</summary>
    void CheckPendingMove()
    {
        var cfg = AppConfig.Load();
        var dest = cfg.PendingMove;
        if (dest == null) return;
        var j = MoveJournal.Load(dest);
        if (j == null)
        {
            var drive = Path.GetPathRoot(dest);
            if (!string.IsNullOrEmpty(drive) && Directory.Exists(drive))
            {
                cfg.PendingMove = null; // ya no hay nada a medias (se deshizo o se borró)
                try { cfg.Save(); } catch { }
            }
            else
                AppDialog.Show(this, L.T($"There is an unfinished transfer of the main folder, but the destination cannot be found:\n\n{dest}\n\n", $"Hay un traslado de la carpeta principal sin terminar, pero no se encuentra el destino:\n\n{dest}\n\n") +
                    L.T("Connect that disk and reopen the app to resume it.", "Conecta ese disco y vuelve a abrir la app para retomarlo."), L.T("Pending transfer", "Traslado pendiente"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string msg = j.Phase == MoveJournal.PhaseVerified
            ? L.T($"The transfer to\n{j.Dest}\nis copied and verified, but you still need to decide whether to delete the source:\n{j.Source}", $"El traslado a\n{j.Dest}\nya está copiado y verificado, pero falta decidir si se borra el origen:\n{j.Source}")
            : L.T($"There is an unfinished transfer of the main folder:\n\n{j.Source}\n→ {j.Dest}\n\n", $"Hay un traslado de la carpeta principal sin terminar:\n\n{j.Source}\n→ {j.Dest}\n\n") +
              L.T($"{j.VerifiedCount:N0} of {j.Files.Count:N0} files are already copied and verified. Resuming does not repeat or lose anything.", $"{j.VerifiedCount:N0} de {j.Files.Count:N0} archivos ya están copiados y verificados. Al retomarlo no se repite ni se pierde nada.");
        if (AppDialog.Show(this, msg, L.T("Pending transfer", "Traslado pendiente"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                L.T("Resume", "Retomar"), L.T("Later", "Más tarde")) == MessageBoxResult.Yes)
            RunMove(MoveRootWindow.Resume(j));
    }

    // ---------- Filtros y lista ----------

    void ReloadSidebar()
    {
        if (svc == null) return;

        var selectedYear = (YearList.SelectedItem as YearItem)?.Year;
        var years = new List<YearItem> { new(null, L.T("All folders", "Todas las carpetas")) };
        years.AddRange(svc.MainFolders().Select(y => new YearItem(y, y)));
        UpdateFolderSizes(years);
        reloadingSidebar = true;
        YearList.ItemsSource = years;
        YearList.SelectedItem = years.FirstOrDefault(y => y.Year == selectedYear) ?? years[0];
        reloadingSidebar = false;

        var checkedIds = tagFilters.Where(t => t.IsChecked).Select(t => t.FileTag.Id).ToHashSet();
        tagFilters = svc.Data.Tags
            .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase)
            .Select(t => new TagChoice(t, checkedIds.Contains(t.Id)))
            .ToList();
        TagFilterList.ItemsSource = tagFilters;
        NoTagsText.Visibility = tagFilters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TagsView.Sync();
        UpdateFavoritesButton();
    }

    // Dónde está parado el usuario: carpeta principal (null = todas) y subcarpeta dentro de ella ("" = su raíz)
    string? locYear;
    string locPath = "";
    bool reloadingSidebar;

    static string FolderKey(string year, string path) => $"{year}|{path.ToLowerInvariant()}";

    void Refresh()
    {
        if (svc == null) return;
        UpdateFavoritesButton();

        // Si la carpeta actual ya no existe (se borró o movió), subir hasta una que exista
        if (locYear != null && !svc.Data.Years.Contains(locYear)) locYear = null;
        if (locYear is string ly)
            while (locPath.Length > 0 && !Directory.Exists(svc.FolderFullPath(ly, locPath)))
                locPath = Path.GetDirectoryName(locPath) ?? "";
        else locPath = "";

        var required = tagFilters.Where(t => t.IsChecked).Select(t => t.FileTag.Id).ToList();
        var q = SearchBox.Text.Trim();
        bool searching = q.Length > 0 || required.Count > 0;
        var tagsById = svc.Data.Tags.ToDictionary(t => t.Id);

        List<FileTag> TagsOf(IEnumerable<string> ids) =>
            ids.Where(tagsById.ContainsKey).Select(id => tagsById[id])
               .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToList();

        bool Matches(string name, List<string> tagIds, string? note = null) =>
            required.All(tagIds.Contains)
            && (q.Length == 0
                || name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || (note != null && note.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                || tagIds.Any(id => tagsById.TryGetValue(id, out var t) && t.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase)));

        // Cuántos archivos hay dentro de cada carpeta (contando subcarpetas)
        var counts = new Dictionary<string, int>();
        foreach (var f in svc.Data.Files)
            for (var dir = Path.GetDirectoryName(f.FileName) ?? ""; dir.Length > 0; dir = Path.GetDirectoryName(dir) ?? "")
            {
                var k = FolderKey(f.Year, dir);
                counts[k] = counts.GetValueOrDefault(k) + 1;
            }
        var folderInfo = svc.Data.Folders.GroupBy(f => FolderKey(f.Year, f.Path)).ToDictionary(g => g.Key, g => g.First());

        bool FolderIsNew(string y, string path) =>
            folderInfo.GetValueOrDefault(FolderKey(y, path)) is not { TagIds.Count: > 0, Pending: false };

        // Los archivados no salen en ninguna vista ni búsqueda, salvo con «Incluir archivados»
        bool Shown(FileEntry f) => includeArchived || !f.Archived;

        // Cuántos elementos hay en «Nuevos» (en todas las carpetas), para el botón de arriba
        int newCount = svc.Data.Files.Count(f => IsNewFile(f) && Shown(f))
            + svc.Data.Years.Sum(y => svc.SubFolders(y, "", recursive: false).Count(p => FolderIsNew(y, p)));
        // Contador en una burbuja al lado de «Nuevos»
        NewBadgeText.Text = newCount > 99 ? "99+" : newCount.ToString();
        NewBadge.Visibility = newCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (showNew)
        {
            NewButton.Style = (Style)FindResource("PrimaryButton");
            NewBadge.Background = System.Windows.Media.Brushes.White;
            NewBadgeText.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        }
        else
        {
            NewButton.ClearValue(StyleProperty); // vuelve al estilo normal de botón (con los colores del tema)
            NewBadge.SetResourceReference(Border.BackgroundProperty, "Accent");
            NewBadgeText.Foreground = System.Windows.Media.Brushes.White;
        }

        var years = locYear is string y0 ? new List<string> { y0 } : svc.MainFolders();
        var folderRows = new List<FileRow>();
        var fileRows = new List<FileRow>();

        if (showNew)
        {
            // «Nuevos»: lo que se subió y todavía no se confirmó (lo que está directamente en cada carpeta principal).
            // Lo que ya tiene etiquetas se queda aquí hasta pulsar «Confirmar».
            locPath = "";
            foreach (var y in years)
            {
                foreach (var path in svc.SubFolders(y, "", recursive: false))
                {
                    var info = folderInfo.GetValueOrDefault(FolderKey(y, path));
                    var ids = info?.TagIds ?? new List<string>();
                    if (FolderIsNew(y, path) && Matches(path, ids))
                        folderRows.Add(new FileRow(y, path, svc.FolderFullPath(y, path), info,
                            TagsOf(ids), counts.GetValueOrDefault(FolderKey(y, path))));
                }
                foreach (var f in svc.Data.Files.Where(f => f.Year == y))
                    if (IsNewFile(f) && Shown(f) && Matches(Path.GetFileName(f.FileName), f.TagIds, f.Note))
                        fileRows.Add(new FileRow(f, svc.FullPath(f), TagsOf(f.TagIds)));
            }
        }
        else foreach (var y in years)
        {
            // Sin búsqueda: solo lo que está directamente en la carpeta actual (como el Explorador).
            // Con búsqueda o etiquetas marcadas: todo lo que hay dentro, en cualquier subcarpeta.
            foreach (var path in svc.SubFolders(y, locPath, recursive: searching))
            {
                var info = folderInfo.GetValueOrDefault(FolderKey(y, path));
                var ids = info?.TagIds ?? new List<string>();
                if (!Matches(Path.GetFileName(path), ids)) continue;
                folderRows.Add(new FileRow(y, path, svc.FolderFullPath(y, path), info, TagsOf(ids),
                    counts.GetValueOrDefault(FolderKey(y, path))));
            }

            foreach (var f in svc.Data.Files.Where(f => f.Year == y))
            {
                bool here = searching
                    ? LibraryService.IsUnder(f.FileName, locPath)
                    : (Path.GetDirectoryName(f.FileName) ?? "").Equals(locPath, StringComparison.OrdinalIgnoreCase);
                if (here && Shown(f) && Matches(Path.GetFileName(f.FileName), f.TagIds, f.Note))
                    fileRows.Add(new FileRow(f, svc.FullPath(f), TagsOf(f.TagIds)));
            }
        }

        var rows = folderRows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Year)
            .Concat(fileRows.OrderByDescending(r => r.AddedAt))
            .ToList();

        FileList.ItemsSource = rows;
        UpdateBreadcrumb();

        EmptyText.Text = showNew ? (searching ? L.T("Nothing matches those filters.", "No se encontró nada con esos filtros.") : L.T("Everything is confirmed! Nothing new here.", "¡Todo está confirmado! No hay nada nuevo."))
            : searching ? L.T("Nothing matches those filters.", "No se encontró nada con esos filtros.")
            : locPath.Length > 0 ? L.T("This folder is empty.", "Esta carpeta está vacía.")
            : L.T("No files here.\nDrag files or folders into this window, or use the “Add” buttons.", "No hay archivos aquí.\nArrastra archivos o carpetas a esta ventana, o usa los botones «Subir».");
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
        var what = L.T($"{Plural(folderRows.Count, "folder", "folders")} · {Plural(fileRows.Count, "file", "files")}", $"{Plural(folderRows.Count, "carpeta", "carpetas")} · {Plural(fileRows.Count, "archivo", "archivos")}");
        StatusText.Text = showNew
            ? L.T($"New: {what} · tag them and press “Confirm” to move them out of here", $"Nuevos: {what} · ponles etiquetas y pulsa «Confirmar» para que salgan de aquí")
            : searching
            ? L.T($"Results: {what} (of {svc.Data.Files.Count} files in total)", $"Resultados: {what} (de {svc.Data.Files.Count} archivos en total)")
            : L.T($"{what} here · {svc.Data.Files.Count} files in total", $"{what} aquí · {svc.Data.Files.Count} archivos en total");
        int hidden = includeArchived ? 0 : svc.Data.Files.Count(f => f.Archived);
        if (hidden > 0) StatusText.Text += hidden == 1 ? L.T(" · 1 archived file hidden", " · 1 archivado oculto") : L.T($" · {hidden} archived files hidden", $" · {hidden} archivados ocultos");
    }

    // ---------- Archivar ----------

    bool includeArchived;

    void IncludeArchived_Click(object sender, RoutedEventArgs e)
    {
        includeArchived = IncludeArchivedBox.IsChecked == true;
        RefreshKeepingSelection(SelectedRows().Select(StayKey).ToHashSet());
    }

    /// <summary>Botón y menú: «Archivar» o «Desarchivar» según lo seleccionado (solo cuentan los archivos).</summary>
    void UpdateArchiveButton(List<FileRow> rows)
    {
        var files = rows.Where(r => !r.IsFolder).ToList();
        bool unarchive = files.Count > 0 && files.All(r => r.IsArchived);
        ArchiveButton.IsEnabled = files.Count > 0;
        ArchiveButtonText.Text = unarchive ? L.T("Unarchive", "Desarchivar") : L.T("Archive", "Archivar");
        ArchiveButton.ToolTip = files.Count == 0 ? L.T("Folders cannot be archived", "Las carpetas no se archivan")
            : unarchive ? L.T("Show it in the app again", "Volver a mostrarlo en la app")
            : L.T("Hide it in the app without moving or deleting it (still visible in File Explorer)", "Ocultarlo en la app sin moverlo ni borrarlo (sigue visible en el Explorador de Windows)");
    }

    void Archive_Click(object sender, RoutedEventArgs e)
    {
        var files = SelectedRows().Where(r => !r.IsFolder).ToList();
        if (files.Count == 0) return;
        SetArchived(files, archive: !files.All(r => r.IsArchived));
    }

    void SetArchived(List<FileRow> files, bool archive)
    {
        if (svc == null) return;
        int folders = SelectedRows().Count(r => r.IsFolder);
        if (archive)
        {
            var cfg = AppConfig.Load();
            if (!cfg.ArchiveInfoShown)
            {
                // Que nadie confíe en archivar para proteger algo
                if (AppDialog.Show(this,
                        L.T("Archiving only hides files inside Archivum: it does not move, delete or protect them.\n\n", "Archivar oculta los archivos solo dentro de Archivum: no los mueve, no los borra y no los protege.\n\n") +
                        L.T("Anyone with access to the folder can see them in File Explorer.\n\n", "Cualquier persona con acceso a la carpeta puede verlos en el Explorador de Windows.\n\n") +
                        L.T("To see them here again, check “Include archived” in the left sidebar.", "Para volver a verlos aquí, marca «Incluir archivados» en la barra de la izquierda."),
                        L.T("Archive", "Archivar"), MessageBoxButton.OKCancel, MessageBoxImage.Information, L.T("Archive", "Archivar"), L.T("Cancel", "Cancelar")) != MessageBoxResult.OK)
                    return;
                cfg.ArchiveInfoShown = true;
                try { cfg.Save(); } catch { /* no es grave */ }
            }
        }
        int changed = 0;
        foreach (var r in files)
            if (r.Entry!.Archived != archive) { r.Entry.Archived = archive; changed++; }
        if (changed > 0)
        {
            try { svc.Save(); }
            catch (Exception ex) { ShowError(L.T("The changes could not be saved.", "No se pudieron guardar los cambios."), ex); }
        }
        var keys = SelectedRows().Select(StayKey).ToHashSet();
        RefreshKeepingSelection(keys);
        UpdateDriveInfo();
        string n(int c) => c == 1 ? L.T("1 file", "1 archivo") : L.T($"{c} files", $"{c} archivos");
        StatusText.Text = (changed == 0 ? L.T("Nothing changed.", "No cambió nada.")
                : archive ? L.T($"{n(changed)} archived: no longer shown in the views (still in {(changed == 1 ? "its" : "their")} folder and in File Explorer).", $"{n(changed)} archivado{(changed == 1 ? "" : "s")}: ya no sale{(changed == 1 ? "" : "n")} en las vistas ({(changed == 1 ? "sigue" : "siguen")} en su carpeta y en el Explorador).")
                : L.T($"{n(changed)} unarchived.", $"{n(changed)} desarchivado{(changed == 1 ? "" : "s")}."))
            + (folders > 0 ? L.T($" Skipped {folders} folder{(folders == 1 ? "" : "s")}: folders cannot be archived.", $" Se omitieron {folders} carpeta{(folders == 1 ? "" : "s")}: las carpetas no se archivan.") : "");
    }

    // ---------- Nuevos (sin etiquetas) ----------

    bool showNew;
    bool refreshingSelection;

    static string StayKey(string year, bool isFolder, string path) => $"{(isFolder ? 'd' : 'f')}|{year}|{path.ToLowerInvariant()}";
    static string StayKey(FileRow r) => StayKey(r.Year, r.IsFolder, r.RelativePath);

    /// <summary>Archivo sin etiquetas o sin confirmar, esté suelto o dentro de una carpeta.</summary>
    internal static bool IsNewFile(FileEntry f) => f.TagIds.Count == 0 || f.Pending;

    /// <summary>¿Está en «Nuevos»? Archivo sin confirmar, o carpeta (directamente en una principal) sin confirmar.</summary>
    bool IsNewRow(FileRow r)
    {
        if (!r.IsFolder) return IsNewFile(r.Entry!);
        if (r.RelativePath.Contains(Path.DirectorySeparatorChar)) return false;
        var info = svc!.Data.Folders.FirstOrDefault(f => f.Year == r.Year
            && f.Path.Equals(r.RelativePath, StringComparison.OrdinalIgnoreCase));
        return info == null || info.TagIds.Count == 0 || info.Pending;
    }

    /// <summary>Lo que estaba en «Nuevos» y ahora tiene etiquetas queda «sin confirmar» (sigue en «Nuevos»).</summary>
    void MarkPending(IEnumerable<FileRow> wereNew)
    {
        foreach (var r in wereNew)
        {
            if (r.IsFolder)
            {
                var info = svc!.Folder(r.Year, r.RelativePath);
                info.Pending = info.TagIds.Count > 0;
            }
            else r.Entry!.Pending = r.Entry.TagIds.Count > 0;
        }
    }

    void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var rows = SelectedRows().Where(IsNewRow).ToList();
        if (rows.Count == 0) return;
        var ready = rows.Where(r => r.Tags.Count > 0).ToList();
        if (ready.Count == 0)
        {
            StatusText.Text = L.T("Add at least one tag before confirming.", "Ponle al menos una etiqueta antes de confirmar.");
            return;
        }
        // Recordar dónde estaba, para seleccionar el siguiente y seguir rápido
        var list = ((IEnumerable<FileRow>)FileList.ItemsSource).ToList();
        int at = list.IndexOf(ready[0]);

        foreach (var r in ready)
        {
            if (r.IsFolder) svc.Folder(r.Year, r.RelativePath).Pending = false;
            else r.Entry!.Pending = false;
        }
        try { svc.Save(); }
        catch (Exception ex) { ShowError(L.T("The changes could not be saved.", "No se pudieron guardar los cambios."), ex); }
        ReloadSidebar();
        if (!showNew) RefreshKeepingSelection(SelectedRows().Select(StayKey).ToHashSet()); // fuera de «Nuevos» sigue seleccionado
        else Refresh();

        var now = ((IEnumerable<FileRow>)FileList.ItemsSource).ToList();
        if (showNew && now.Count > 0 && at >= 0)
        {
            var next = now[Math.Min(at, now.Count - 1)];
            FileList.SelectedItem = next;
            FileList.ScrollIntoView(next);
            (FileList.ItemContainerGenerator.ContainerFromItem(next) as UIElement)?.Focus();
        }
        int skipped = rows.Count - ready.Count;
        StatusText.Text = (ready.Count == 1 ? L.T($"“{ready[0].Name}” confirmed.", $"«{ready[0].Name}» confirmado.") : L.T($"{ready.Count} items confirmed.", $"{ready.Count} elementos confirmados."))
            + (skipped > 0 ? L.T($" {skipped} without tags remain in “New”.", $" {skipped} sin etiquetas siguen en «Nuevos».") : "");
    }

    void NewItems_Click(object sender, RoutedEventArgs e)
    {
        ShowFiles();
        showNew = !showNew;
        locYear = (YearList.SelectedItem as YearItem)?.Year;
        locPath = "";
        Refresh();
    }

    // ---------- Navegación por carpetas ----------

    void UpdateBreadcrumb()
    {
        var crumbs = new List<(string Label, string? Year, string Path)>();
        string? sidebarYear = (YearList.SelectedItem as YearItem)?.Year;
        if (showNew)
        {
            Breadcrumb.ItemsSource = new List<Crumb>
            {
                new(sidebarYear ?? L.T("All folders", "Todas las carpetas"), sidebarYear, "", true, false),
                new(L.T("New", "Nuevos"), sidebarYear, "", false, true),
            };
            BackButton.IsEnabled = true;
            return;
        }
        if (sidebarYear == null) crumbs.Add((L.T("All folders", "Todas las carpetas"), null, ""));
        if (locYear is string y)
        {
            crumbs.Add((y, y, ""));
            var acc = "";
            foreach (var part in locPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                acc = acc.Length == 0 ? part : Path.Combine(acc, part);
                crumbs.Add((part, y, acc));
            }
        }
        Breadcrumb.ItemsSource = crumbs
            .Select((c, i) => new Crumb(c.Label, c.Year, c.Path, i == 0, i == crumbs.Count - 1))
            .ToList();
        BackButton.IsEnabled = CanGoUp();
    }

    bool CanGoUp() => locPath.Length > 0 || (locYear != null && (YearList.SelectedItem as YearItem)?.Year == null);

    void NavigateTo(string? year, string path)
    {
        showNew = false; // ir a una carpeta sale de «Nuevos»
        locYear = year;
        locPath = year == null ? "" : path;
        Refresh();
        if (FileList.Items.Count > 0) FileList.ScrollIntoView(FileList.Items[0]);
    }

    void GoUp()
    {
        if (showNew) NavigateTo((YearList.SelectedItem as YearItem)?.Year, "");
        else if (locPath.Length > 0) NavigateTo(locYear, Path.GetDirectoryName(locPath) ?? "");
        else if (CanGoUp()) NavigateTo(null, "");
    }

    /// <summary>Entra a una carpeta (quita la búsqueda para ver todo lo que tiene).</summary>
    void OpenFolder(FileRow row)
    {
        if (SearchBox.Text.Length > 0 || tagFilters.Any(t => t.IsChecked))
        {
            foreach (var t in tagFilters) t.IsChecked = false;
            SearchBox.TextChanged -= Search_TextChanged;
            SearchBox.Clear();
            SearchHint.Visibility = Visibility.Visible;
            SearchBox.TextChanged += Search_TextChanged;
        }
        NavigateTo(row.Year, row.RelativePath);
    }

    void Back_Click(object sender, RoutedEventArgs e) => GoUp();

    void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Crumb c) return;
        if (showNew && c.Last) return; // ya está en «Nuevos»
        NavigateTo(c.Year, c.Path);
    }

    void Window_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1 && !isCopying) { GoUp(); e.Handled = true; } // botón "atrás" del mouse
    }

    void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (reloadingSidebar) return;
        ShowFiles();
        // Al elegir una carpeta en la barra lateral se vuelve a su raíz
        locYear = (YearList.SelectedItem as YearItem)?.Year;
        locPath = "";
        Refresh();
    }
    void TagFilter_Click(object sender, RoutedEventArgs e) { ShowFiles(); Refresh(); }

    void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        ShowFiles();
        foreach (var t in tagFilters) t.IsChecked = false;
        SearchBox.Clear();
        YearList.SelectedIndex = 0;
        Refresh();
    }

    // ---------- Carpetas principales (barra lateral) ----------

    /// <summary>Crea una carpeta con el nombre que se escriba y entra en ella.</summary>
    void AddYear_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var root = svc.Root;
        var dlg = RenameWindow.ForNewFolder(n => LibraryService.CheckName(root, "", n));
        dlg.Owner = this;
        if (dlg.ShowDialog() != true) return;
        try
        {
            svc.AddYear(dlg.NewName);
            svc.Save();
        }
        catch (Exception ex) { ShowError(L.T("The folder could not be created.", "No se pudo crear la carpeta."), ex); }
        ReloadSidebar();
        SelectMainFolder(dlg.NewName);
    }

    void SelectMainFolder(string name)
    {
        if (YearList.Items.Cast<YearItem>().FirstOrDefault(y => y.Year == name) is { } item) YearList.SelectedItem = item;
    }

    /// <summary>«Todas las carpetas» no es una carpeta: no tiene menú.</summary>
    void YearList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not YearItem { Year: not null } item) { e.Handled = true; return; }
        YearList.SelectedItem = item;
    }

    void RenameYear_Click(object sender, RoutedEventArgs e)
    {
        if (YearList.SelectedItem is YearItem { Year: { } name }) RenameMainFolder(name);
    }

    void RenameMainFolder(string name)
    {
        if (svc == null) return;
        var root = svc.Root;
        var dlg = new RenameWindow(name, true, n => LibraryService.CheckName(root, name, n)) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        ApplyMainFolderName(name, dlg.NewName);
    }

    void ApplyMainFolderName(string name, string newName)
    {
        SaveNote();
        StopHashing(); // que no quede ningún archivo de la carpeta abierto
        Preview.Release();
        bool done = false;
        try
        {
            svc!.RenameMainFolder(name, newName);
            done = true;
        }
        catch (Exception ex) { ShowError(L.T($"“{name}” could not be renamed.", $"No se pudo cambiar el nombre de «{name}»."), ex); }
        if (done && folderSizes.Remove(name, out var size)) folderSizes[newName] = size;
        SaveAndRefresh();
        if (done) SelectMainFolder(newName);
        StartHashing();
    }

    void DeleteYear_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || YearList.SelectedItem is not YearItem { Year: { } name }) return;
        var dlg = RenameWindow.ForDelete(name, DeleteInfo(name));
        dlg.Owner = this;
        if (dlg.ShowDialog() == true) DeleteMainFolder(name);
    }

    string DeleteInfo(string name)
    {
        int files = svc!.Data.Files.Count(f => f.Year == name);
        var size = folderSizes.TryGetValue(name, out var s) ? $" ({FileRow.FormatSize(s)})" : "";
        return files == 0
            ? L.T("It has no files. It will be sent to the Recycle Bin.", "No tiene archivos. Se enviará a la papelera de reciclaje.")
            : L.T($"It will be sent to the Recycle Bin with everything inside it: {files} {(files == 1 ? "file" : "files")}{size}.", $"Se enviará a la papelera de reciclaje con todo lo que tiene adentro: {files} {(files == 1 ? "archivo" : "archivos")}{size}.");
    }

    void DeleteMainFolder(string name)
    {
        SaveNote();
        StopHashing(); // que no quede ningún archivo de la carpeta abierto
        sizesCancel?.Cancel();
        Preview.Release();
        bool done = false;
        try
        {
            svc!.DeleteMainFolder(name);
            done = true;
        }
        catch (Exception ex) { ShowError(L.T($"“{name}” could not be deleted. One of its files may be open in another program.", $"No se pudo eliminar «{name}». Puede que alguno de sus archivos esté abierto en otro programa."), ex); }
        if (done) folderSizes.Remove(name);
        SaveAndRefresh();
        UpdateDupsBadge();
        StartHashing();
        if (done) StatusText.Text = L.T($"“{name}” was sent to the Recycle Bin.", $"«{name}» se envió a la papelera de reciclaje.");
    }

    void ShowYear_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || YearList.SelectedItem is not YearItem { Year: { } name }) return;
        try { Process.Start(new ProcessStartInfo(svc.YearFolder(name)) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(L.T("The folder could not be opened.", "No se pudo abrir la carpeta."), ex); }
    }

    /// <summary>Lo último que se supo que pesa cada carpeta: se muestra mientras se vuelve a sumar.</summary>
    readonly Dictionary<string, long> folderSizes = new();
    string? folderSizesRoot;
    CancellationTokenSource? sizesCancel;

    /// <summary>Suma en segundo plano lo que pesa cada carpeta y lo pone al lado de su nombre.</summary>
    async void UpdateFolderSizes(List<YearItem> items)
    {
        sizesCancel?.Cancel();
        var cancel = sizesCancel = new CancellationTokenSource();
        if (folderSizesRoot != svc!.Root) { folderSizes.Clear(); folderSizesRoot = svc.Root; }

        void Show()
        {
            foreach (var i in items.Where(i => i.Year != null && folderSizes.ContainsKey(i.Year)))
                i.SizeText = FileRow.FormatSize(folderSizes[i.Year!]);
            // El total, solo cuando se conocen todas
            if (items.All(i => i.Year == null || folderSizes.ContainsKey(i.Year)))
                items[0].SizeText = FileRow.FormatSize(items.Where(i => i.Year != null).Sum(i => folderSizes[i.Year!]));
        }

        Show();
        try
        {
            await Task.Delay(300, cancel.Token); // varios cambios seguidos se suman una sola vez
            foreach (var name in items.Select(i => i.Year).OfType<string>())
            {
                var dir = svc.YearFolder(name);
                long? size = await Task.Run(() =>
                {
                    try { return (long?)LibraryService.FolderSize(dir, cancel.Token); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; } // cambió mientras se sumaba
                });
                if (cancel.IsCancellationRequested) return;
                if (size is { } s) folderSizes[name] = s;
                Show();
            }
        }
        catch (OperationCanceledException) { /* ya hay otra suma más nueva */ }
    }

    // ---------- Subir archivos ----------

    bool isCopying;

    void Upload_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var dlg = new OpenFileDialog { Multiselect = true, Title = L.T("Choose the files you want to add", "Elige los archivos que quieres subir") };
        if (dlg.ShowDialog(this) == true) _ = ImportPaths(dlg.FileNames);
    }

    void UploadFolder_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var dlg = new OpenFolderDialog { Multiselect = true, Title = L.T("Choose the folder (or folders) you want to add", "Elige la carpeta (o carpetas) que quieres subir") };
        if (dlg.ShowDialog(this) == true) _ = ImportPaths(dlg.FolderNames);
    }

    void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        // Arrastre de filas de la lista hacia una etiqueta: lo deciden las etiquetas (fuera de ellas no se puede soltar)
        if (e.Data.GetDataPresent(RowsDragFormat)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = isCopying || !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
            : DropMoves(e) ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>Al soltar se mueve; con Ctrl (o si el programa de origen solo deja copiar) se copia, como en el Explorador.</summary>
    static bool DropMoves(DragEventArgs e) =>
        e.AllowedEffects.HasFlag(DragDropEffects.Move) && !e.KeyStates.HasFlag(DragDropKeyStates.ControlKey);

    void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(RowsDragFormat)) return;
        e.Handled = true;
        bool move = DropMoves(e);
        // El original lo quita la app cuando ya está a salvo: al otro programa se le dice que no borre nada
        e.Effects = move ? DragDropEffects.None : DragDropEffects.Copy;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) _ = ImportPaths(paths, move);
    }

    /// <summary>
    /// Seguro: alguna vez el proceso quedó vivo sin ventana después de cerrar (y no dejaba abrir ni actualizar la app).
    /// Si en 3 segundos no terminó solo, se termina aquí. Todo se guarda antes de cerrar la ventana.
    /// </summary>
    static void EnsureExit() => new Thread(() =>
    {
        Thread.Sleep(3000);
        System.Diagnostics.Process.GetCurrentProcess().Kill();
    }) { IsBackground = true }.Start();

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveNote(); // por si se estaba escribiendo una nota
        IdeasView.Flush();
        if (!isCopying) { StopHashing(); return; }
        e.Cancel = true;
        AppDialog.Show(this, L.T("Wait until the files finish copying.", "Espera a que termine de copiar los archivos."), L.T("Copying", "Copiando"),
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Sube archivos y/o carpetas completas (con sus subcarpetas).</summary>
    /// <param name="moveByDefault">La opción de quitar los originales aparece marcada (al soltar) o desmarcada (botones «Subir»).</param>
    async Task ImportPaths(IEnumerable<string> paths, bool moveByDefault = false)
    {
        if (svc == null || isCopying) return;
        var lib = svc;

        var files = paths.Where(File.Exists).ToList();
        var folders = paths.Where(Directory.Exists).ToList();

        var inside = folders.Where(lib.IsInLibrary).ToList();
        if (inside.Count > 0)
        {
            AppDialog.Show(this, L.T($"You cannot add the folder “{Path.GetFileName(lib.Root)}” or anything already inside its folders.", $"No se puede subir la carpeta «{Path.GetFileName(lib.Root)}» ni algo que ya esté en sus carpetas."),
                L.T("Add", "Subir"), MessageBoxButton.OK, MessageBoxImage.Information);
            folders = folders.Except(inside).ToList();
        }
        if (files.Count == 0 && folders.Count == 0) return;

        try
        {
            SetBusy(true, L.T("Checking folders...", "Revisando carpetas..."));

            // Contar los archivos de cada carpeta para mostrarlo en el diálogo
            var folderCounts = await Task.Run(() => folders.Select(LibraryService.CountFiles).ToList());
            bool canMove = await Task.Run(() => lib.CanMoveIn(files, folders));
            int total = files.Count + folderCounts.Sum();
            if (total == 0)
            {
                SetBusy(false);
                AppDialog.Show(this, L.T("The chosen folders are empty.", "Las carpetas elegidas están vacías."), L.T("Add", "Subir"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var names = folders.Select((f, i) => L.T($"📁 {Path.GetFileName(Path.TrimEndingDirectorySeparator(f))}  ({folderCounts[i]} {(folderCounts[i] == 1 ? "file" : "files")})", $"📁 {Path.GetFileName(Path.TrimEndingDirectorySeparator(f))}  ({folderCounts[i]} archivos)"))
                .Concat(files.Select(f => Path.GetFileName(f)))
                .ToList();
            var title = folders.Count > 0 ? L.T("Add folder", "Subir carpeta") : L.T("Add files", "Subir archivos");

            SetBusy(false);
            string? defaultYear = locYear ?? (YearList.SelectedItem as YearItem)?.Year;
            string? hint = folders.Count == 0 ? null
                : files.Count == 0 ? L.T("Tags are applied to the folder, not to each file inside.", "Las etiquetas se ponen a la carpeta, no a cada archivo de adentro.")
                : L.T("Tags are applied to each folder and each loose file, not to the files inside the folders.", "Las etiquetas se ponen a cada carpeta y a cada archivo suelto, no a los archivos dentro de las carpetas.");
            var dlg = new FileDetailsWindow(lib, names, defaultYear, Array.Empty<string>(), title, L.T("Add", "Subir"), total,
                tagsHint: hint, onlyFolders: files.Count == 0) { Owner = this };
            if (canMove) dlg.OfferMove(moveByDefault);
            if (dlg.ShowDialog() != true) return;
            string year = dlg.SelectedYear;
            var tagIds = dlg.SelectedTagIds;
            bool move = canMove && dlg.MoveOriginals;

            SetBusy(true, L.T("Preparing...", "Preparando..."));
            var topFolders = new List<string>();
            var jobs = await Task.Run(() => lib.PlanImport(files, folders, year, topFolders, move));

            CopyProgress.Maximum = jobs.Count;
            CopyProgress.Value = 0;
            CopyProgress.Visibility = Visibility.Visible;
            var progress = new Progress<(int Done, string Name)>(p =>
            {
                CopyProgress.Value = p.Done;
                StatusText.Text = $"{(move ? L.T("Moving", "Moviendo") : L.T("Copying", "Copiando"))} {p.Done} {L.T("of", "de")} {jobs.Count}: {p.Name}";
            });

            var (copied, errors, leftBehind) = await Task.Run(() =>
            {
                var left = new List<string>();
                var ok = new List<LibraryService.ImportJob>();
                var err = new List<string>();
                IProgress<(int, string)> report = progress;
                for (int i = 0; i < jobs.Count; i++)
                {
                    var job = jobs[i];
                    try
                    {
                        if (!move) lib.CopyJob(job, year);
                        else if (lib.MoveJob(job, year) is { } warning) left.Add($"• {job.Source}: {warning}");
                        ok.Add(job);
                    }
                    catch (Exception ex) { err.Add($"• {job.TargetRelative}: {ex.Explain()}"); }
                    report.Report((i + 1, Path.GetFileName(job.Source)));
                }
                if (move) LibraryService.RemoveMovedFolders(folders);
                return (ok, err, left);
            });

            // Archivos sueltos: llevan las etiquetas. Archivos dentro de una carpeta: sin etiquetas;
            // las etiquetas se le ponen a la carpeta.
            foreach (var job in copied.Where(j => !j.Hidden))
            {
                bool loose = !job.TargetRelative.Contains(Path.DirectorySeparatorChar);
                lib.AddEntry(job.TargetRelative, year, loose ? tagIds : Array.Empty<string>());
            }
            foreach (var top in topFolders)
            {
                Directory.CreateDirectory(lib.FolderFullPath(year, top));
                // Sin etiquetas elegidas, la carpeta lleva al menos «carpeta»
                lib.SetFolderTags(year, top, tagIds.Count == 0 && lib.FolderTag is { } ft ? new() { ft.Id } : tagIds);
            }
            SetBusy(false);
            SaveAndRefresh();
            StartHashing(); // los duplicados se actualizan al importar

            if (errors.Count > 0)
                AppDialog.Show(this,
                    L.T($"{copied.Count} of {jobs.Count} files were added. These could not be {(move ? "moved and are still where they were" : "copied")}:\n\n", $"Se subieron {copied.Count} de {jobs.Count} archivos. Estos no se pudieron {(move ? "mover y siguen donde estaban" : "copiar")}:\n\n") +
                    string.Join("\n", errors.Take(15)) + (errors.Count > 15 ? L.T($"\n... and {errors.Count - 15} more", $"\n... y {errors.Count - 15} más") : ""),
                    L.T("Add", "Subir"), MessageBoxButton.OK, MessageBoxImage.Warning);
            if (leftBehind.Count > 0)
                AppDialog.Show(this,
                    L.T("Everything is in the library, but these originals could not be removed from their place:\n\n", "Todo quedó en la biblioteca, pero estos originales no se pudieron quitar de su lugar:\n\n") +
                    string.Join("\n", leftBehind.Take(15)) + (leftBehind.Count > 15 ? L.T($"\n... and {leftBehind.Count - 15} more", $"\n... y {leftBehind.Count - 15} más") : ""),
                    L.T("Add", "Subir"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            SaveAndRefresh();
            ShowError(L.T("The files could not be added.", "No se pudo completar la subida."), ex);
        }
    }

    /// <summary>Bloquea la ventana mientras se copian archivos.</summary>
    void SetBusy(bool busy, string? message = null)
    {
        isCopying = busy;
        HeaderBar.IsEnabled = !busy;
        BodyGrid.IsEnabled = !busy;
        Cursor = busy ? Cursors.Wait : null;
        if (!busy) CopyProgress.Visibility = Visibility.Collapsed;
        if (message != null) StatusText.Text = message;
    }

    // ---------- Acciones sobre archivos ----------

    List<FileRow> SelectedRows() => FileList.SelectedItems.Cast<FileRow>().ToList();

    void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is FileRow row) ViewOrOpen(row);
    }

    /// <summary>
    /// Flechas arriba y abajo en toda la ventana: recorren la lista de archivos, o desplazan el panel de
    /// etiquetas o el de duplicados, aunque el último clic haya sido en otra parte (un botón, el buscador...).
    /// </summary>
    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down) || Keyboard.Modifiers != ModifierKeys.None) return;
        var focus = Keyboard.FocusedElement;
        // Los menús, las listas desplegables y los controles deslizantes usan las flechas para lo suyo
        if (InputManager.Current.IsInMenuMode || focus is MenuBase or MenuItem or ComboBox or ComboBoxItem or Slider) return;
        int dir = e.Key == Key.Down ? 1 : -1;

        if (TagsView.IsVisible) { TagsView.ScrollLines(dir); e.Handled = true; }
        else if (DupsView.IsVisible) { DupsView.ScrollLines(dir); e.Handled = true; }
        else if (FilesView.IsVisible)
        {
            if (focus is TextBoxBase && focus != SearchBox) return; // escribiendo una nota o una etiqueta
            // Dentro de la lista (o en las carpetas, si se llegó con Tab) Windows ya lo hace solo
            if (focus is ListBoxItem || focus == YearList) return;
            e.Handled = MoveInList(dir);
        }
    }

    /// <summary>Selecciona el archivo anterior o el siguiente y lo deja a la vista, con el teclado en la lista.</summary>
    bool MoveInList(int dir)
    {
        if (!FileList.IsEnabled || FileList.Items.Count == 0) return false;
        int at = FileList.SelectedIndex;
        at = at < 0 ? 0 : Math.Clamp(at + dir, 0, FileList.Items.Count - 1);
        var row = FileList.Items[at];
        FileList.SelectedItem = row;
        FileList.ScrollIntoView(row);
        FileList.UpdateLayout(); // la fila puede no existir todavía si estaba fuera de la vista
        if (FileList.ItemContainerGenerator.ContainerFromItem(row) is UIElement item) item.Focus();
        else FileList.Focus();
        return true;
    }

    /// <summary>Tras elegir una carpeta con el mouse, las flechas pasan a la lista de archivos.</summary>
    void YearList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        Dispatcher.BeginInvoke(() => { if (FilesView.IsVisible) FileList.Focus(); });

    void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { Confirm_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Enter && FileList.SelectedItem is FileRow row) { ViewOrOpen(row); e.Handled = true; }
        else if (e.Key == Key.Delete) { Delete_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Back) { GoUp(); e.Handled = true; }
        else if (e.Key == Key.F2) { Rename_Click(sender, e); e.Handled = true; }
        else if (svc != null && Keyboard.Modifiers == ModifierKeys.None
                 && (e.Key is >= Key.D1 and <= Key.D9 || e.Key is >= Key.NumPad1 and <= Key.NumPad9))
        {
            // Teclas 1-9: poner o quitar la etiqueta número N (en orden alfabético)
            int n = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
            var tags = SortedTags();
            if (n < tags.Count) ToggleTag(tags[n]);
            e.Handled = true;
        }
    }

    void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || FileList.SelectedItems.Count != 1 || FileList.SelectedItem is not FileRow row) return;

        var dir = Path.GetDirectoryName(row.FullPath)!;
        var dlg = new RenameWindow(row.Name, row.IsFolder, n => LibraryService.CheckName(dir, row.Name, n)) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        Preview.Release(); // el video o la foto no deben tener el archivo abierto
        try
        {
            if (row.IsFolder) svc.RenameFolder(row.Year, row.RelativePath, dlg.NewName);
            else svc.RenameFile(row.Entry!, dlg.NewName);
        }
        catch (Exception ex) { ShowError(L.T($"“{row.Name}” could not be renamed.", $"No se pudo cambiar el nombre de «{row.Name}»."), ex); }
        SaveAndRefresh();

        // Volver a seleccionar el elemento con su nombre nuevo
        var renamed = ((IEnumerable<FileRow>)FileList.ItemsSource).FirstOrDefault(r =>
            r.Year == row.Year && r.IsFolder == row.IsFolder && r.Name == dlg.NewName && r.Folder == row.Folder);
        if (renamed != null) { FileList.SelectedItem = renamed; FileList.ScrollIntoView(renamed); }
    }

    /// <summary>Carpetas: se entra en ellas. Fotos y videos: visor. Lo demás: programa de Windows.</summary>
    void ViewOrOpen(FileRow row, List<FileRow>? among = null)
    {
        if (row.IsFolder) OpenFolder(row);
        else switch (MediaViewer.GetKind(row.FullPath))
        {
            case MediaKind.Image or MediaKind.Video or MediaKind.Audio or MediaKind.Paint or MediaKind.Pdf: OpenViewer(row, among); break;
            case MediaKind.Blend or MediaKind.Model3D when BlendFile.FindBlender() != null: Open3D(row); break;
            default: OpenFile(row); break;
        }
    }

    /// <summary>Abre el visor 3D (usa el Blender instalado para leer la malla).</summary>
    void Open3D(FileRow row)
    {
        Preview.Release();
        new Blend3DWindow(row.FullPath) { Owner = this }.Show();
        UpdatePreview();
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in SelectedRows()) OpenFile(row);
    }

    void OpenFile(FileRow row)
    {
        try { Process.Start(new ProcessStartInfo(row.FullPath) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError(L.T($"“{row.Name}” could not be opened.", $"No se pudo abrir «{row.Name}»."), ex); }
    }

    void ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is not FileRow row) return;
        try { Process.Start("explorer.exe", $"/select,\"{row.FullPath}\""); }
        catch (Exception ex) { ShowError(L.T("The folder could not be opened.", "No se pudo abrir la carpeta."), ex); }
    }

    void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var rows = SelectedRows();
        if (rows.Count == 0) return;

        // Etiquetas que todos los elementos seleccionados tienen en común
        var common = rows.Skip(1).Aggregate(rows[0].Tags.Select(t => t.Id),
            (acc, r) => acc.Intersect(r.Tags.Select(t => t.Id))).ToList();
        string? year = rows.Select(r => r.Year).Distinct().Count() == 1 ? rows[0].Year : null;
        bool anyFolder = rows.Any(r => r.IsFolder);

        var dlg = new FileDetailsWindow(svc, rows.Select(r => r.IsFolder ? "📁 " + r.Name : r.Name).ToList(), year, common,
            L.T("Edit folder and tags", "Editar carpeta y etiquetas"), L.T("Save", "Guardar"),
            countUnit: anyFolder ? L.T("items", "elementos") : L.T("files", "archivos"),
            tagsHint: anyFolder ? L.T("For folders, tags are applied to the folder, not to the files inside.", "En las carpetas, las etiquetas se ponen a la carpeta, no a los archivos de adentro.") : null,
            confirmed: rows.Any(r => !IsNewRow(r)), onlyFolders: rows.All(r => r.IsFolder), severalFolders: year == null)
            { Owner = this };
        if (dlg.ShowDialog() != true) return;

        var wereNew = rows.Where(IsNewRow).ToList();
        Preview.Release(); // liberar el archivo si se está mostrando
        var errors = new List<string>();
        // Primero las carpetas (de afuera hacia adentro) y después los archivos sueltos,
        // para que una carpeta se mueva entera con su contenido.
        foreach (var r in rows.Where(r => r.IsFolder).OrderBy(r => r.RelativePath.Length))
        {
            try
            {
                svc.SetFolderTags(r.Year, r.RelativePath, dlg.SelectedTagIds);
                if (wereNew.Contains(r)) MarkPending(new[] { r });
                if (dlg.SelectedYear.Length > 0 && Directory.Exists(r.FullPath)) svc.ChangeFolderYear(r.Year, r.RelativePath, dlg.SelectedYear);
            }
            catch (Exception ex) { errors.Add($"• {r.Name}: {ex.Explain()}"); }
        }
        foreach (var r in rows.Where(r => !r.IsFolder))
        {
            try
            {
                if (dlg.SelectedYear.Length > 0) svc.ChangeYear(r.Entry!, dlg.SelectedYear);
                r.Entry!.TagIds = dlg.SelectedTagIds.ToList();
                if (wereNew.Contains(r)) MarkPending(new[] { r });
            }
            catch (Exception ex) { errors.Add($"• {r.Name}: {ex.Explain()}"); }
        }
        SaveAndRefresh();

        if (errors.Count > 0)
            AppDialog.Show(this, L.T("Some files could not be changed:\n\n", "Algunos archivos no se pudieron cambiar:\n\n") + string.Join("\n", errors),
                L.T("Edit", "Editar"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        var rows = SelectedRows();
        if (rows.Count == 0) return;

        int folders = rows.Count(r => r.IsFolder);
        var what = rows.Count == 1 ? L.T($"“{rows[0].Name}”", $"«{rows[0].Name}»") : L.T($"{rows.Count} items", $"{rows.Count} elementos");
        var extra = folders > 0 ? L.T("\n\nFolders are sent with everything inside them.", "\n\nLas carpetas se envían con todo lo que tienen adentro.") : "";
        if (AppDialog.Show(this, L.T($"Send {what} to the Recycle Bin?{extra}", $"¿Enviar {what} a la papelera de reciclaje?{extra}"), L.T("Delete", "Eliminar"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, L.T("Send to Recycle Bin", "Enviar a la papelera"), L.T("Cancel", "Cancelar")) != MessageBoxResult.Yes) return;

        Preview.Release(); // liberar el archivo si se está mostrando
        foreach (var r in rows.OrderBy(r => r.IsFolder ? 0 : 1))
        {
            try
            {
                if (r.IsFolder) svc.DeleteFolder(r.Year, r.RelativePath);
                else svc.Delete(r.Entry!);
            }
            catch (Exception ex) { ShowError(L.T($"“{r.Name}” could not be deleted.", $"No se pudo eliminar «{r.Name}»."), ex); }
        }
        SaveAndRefresh();
        UpdateDupsBadge();
    }

    // ---------- Vista previa y visor ----------

    void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingSelection) return;
        UpdatePreview();
    }

    // ---------- Nota corta del archivo ----------

    FileRow? noteRow;
    bool loadingNote;

    /// <summary>La nota sale solo con un archivo seleccionado (las carpetas no tienen nota).</summary>
    void UpdateNote(List<FileRow> rows)
    {
        var row = rows.Count == 1 && !rows[0].IsFolder ? rows[0] : null;
        // El mismo archivo (la lista se rehízo): no se toca lo que se está escribiendo
        if (row != null && noteRow?.Entry == row.Entry) { noteRow = row; return; }
        SaveNote(); // se guarda la del archivo anterior antes de cambiar
        noteRow = row;
        NotePanel.Visibility = row != null ? Visibility.Visible : Visibility.Collapsed;
        loadingNote = true;
        NoteBox.Text = row?.Entry!.Note ?? "";
        loadingNote = false;
        UpdateNoteHint();
    }

    void UpdateNoteHint()
    {
        NoteHint.Visibility = NoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteCount.Text = $"{NoteBox.Text.Length}/{FileEntry.MaxNoteLength}";
    }

    void NoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!loadingNote) UpdateNoteHint();
    }

    void NoteBox_LostFocus(object sender, RoutedEventArgs e) => SaveNote();

    void NoteBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SaveNote(); FileList.Focus(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            // Deshacer lo escrito
            loadingNote = true;
            NoteBox.Text = noteRow?.Entry?.Note ?? "";
            loadingNote = false;
            UpdateNoteHint();
            FileList.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Guarda la nota en la biblioteca (el archivo no se modifica).</summary>
    void SaveNote()
    {
        if (svc == null || noteRow?.Entry is not FileEntry entry) return;
        var text = NoteBox.Text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length > FileEntry.MaxNoteLength) text = text[..FileEntry.MaxNoteLength];
        string? value = text.Length == 0 ? null : text;
        if (entry.Note == value) return;
        entry.Note = value;
        try { svc.Save(); }
        catch (Exception ex) { ShowError(L.T("The note could not be saved.", "No se pudo guardar la nota."), ex); return; }
        // Ícono de nota en la lista (sin rehacerla, para no perder el clic que se esté haciendo)
        if (FileList.ItemsSource is IEnumerable<FileRow> rows)
            foreach (var r in rows.Where(r => r.Entry == entry)) r.NotifyNote();
        StatusText.Text = value == null ? L.T($"Note for “{noteRow.Name}” deleted.", $"Nota de «{noteRow.Name}» borrada.") : L.T($"Note for “{noteRow.Name}” saved.", $"Nota de «{noteRow.Name}» guardada.");
    }

    void UpdatePreview()
    {
        var rows = SelectedRows();
        UpdateNote(rows);
        UpdateFileIdeas();
        UpdateArchiveButton(rows);
        UpdateQuickTags(rows);
        UpdateConfirmButton(rows);
        RenameButton.IsEnabled = rows.Count == 1; // renombrar es de uno en uno
        if (rows.Count != 1)
        {
            Preview.Show(null);
            PreviewPlaceholder.Visibility = Visibility.Visible;
            if (rows.Count == 0)
            {
                PreviewInfo.Visibility = Visibility.Collapsed;
                PreviewPlaceholderText.Text = L.T("Select a file to see it here.", "Selecciona un archivo para verlo aquí.");
                return;
            }
            // Varios: se muestran solo las etiquetas, para ponérselas a todos de una vez
            PreviewInfo.Visibility = Visibility.Visible;
            PreviewPlaceholderText.Text = L.T($"{rows.Count} items selected.\n\nThe tags you check below are applied to all of them.", $"{rows.Count} elementos seleccionados.\n\nLas etiquetas que marques abajo se ponen a todos.");
            PreviewName.Text = L.T($"{rows.Count} items selected", $"{rows.Count} elementos seleccionados");
            PreviewDetails.Text = L.T("Checked tag = all of them have it", "Etiqueta marcada = la tienen todos");
            ViewLargeButton.Visibility = Visibility.Collapsed;
            return;
        }

        var row = rows[0];
        PreviewInfo.Visibility = Visibility.Visible;
        if (row.IsFolder)
        {
            Preview.Show(null);
            PreviewPlaceholder.Visibility = Visibility.Visible;
            PreviewPlaceholderText.Text = L.T("Folder\n\nDouble-click to open it.", "Carpeta\n\nDoble clic para abrirla.");
            PreviewName.Text = row.Name;
            PreviewDetails.Text = L.T($"Folder · {row.SizeText} · {row.Year}", $"Carpeta · {row.SizeText} · {row.Year}");
            ViewLargeButton.Content = L.T("Open folder", "Abrir carpeta");
            ViewLargeButton.Visibility = Visibility.Visible;
            return;
        }

        var kind = MediaViewer.GetKind(row.FullPath);
        PreviewPlaceholder.Visibility = Visibility.Collapsed;
        ViewLargeButton.Content = kind is MediaKind.Blend or MediaKind.Model3D ? L.T("View in 3D", "Ver en 3D") : L.T("View larger", "Ver en grande");
        PreviewName.Text = row.Name;
        var type = kind switch
        {
            MediaKind.Image => L.T("Photo", "Foto"), MediaKind.Video => "Video", MediaKind.Audio => "Audio", MediaKind.Blend => L.T("Blender model", "Modelo de Blender"),
            MediaKind.Paint => PaintFile.KindName(row.FullPath) ?? L.T("Drawing", "Dibujo"),
            MediaKind.Pdf or MediaKind.Document or MediaKind.Model3D => DocFile.KindName(row.FullPath) ?? L.T("File", "Archivo"),
            _ => MediaViewer.IsSubstance(row.FullPath) ? L.T("Substance Painter project", "Proyecto de Substance Painter") : L.T("File", "Archivo"),
        };
        PreviewDetails.Text = $"{type} · {row.SizeText} · {row.Year}";
        bool canView = kind is MediaKind.Image or MediaKind.Video or MediaKind.Audio or MediaKind.Paint or MediaKind.Pdf
                       || (kind is MediaKind.Blend or MediaKind.Model3D && BlendFile.FindBlender() != null);
        ViewLargeButton.Visibility = canView ? Visibility.Visible : Visibility.Collapsed;
        // Si ya se está mostrando este mismo archivo no se recarga (al poner etiquetas, confirmar o
        // cambios desde el Explorador): así no se corta el video o audio ni parpadea el PDF.
        if (!string.Equals(Preview.CurrentPath, row.FullPath, StringComparison.OrdinalIgnoreCase))
            Preview.Show(row.FullPath);
    }

    void ViewLarge_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is FileRow row) ViewOrOpen(row);
    }

    /// <summary>Abre el visor grande con todas las fotos y videos de la lista actual.</summary>
    /// <param name="among">Entre qué archivos se pasa de uno a otro en el visor (si no, los de la lista).</param>
    void OpenViewer(FileRow row, List<FileRow>? among = null)
    {
        var media = (among ?? (IEnumerable<FileRow>)FileList.ItemsSource)
            .Where(r => !r.IsFolder && MediaViewer.GetKind(r.FullPath) is MediaKind.Image or MediaKind.Video or MediaKind.Audio or MediaKind.Paint or MediaKind.Pdf)
            .ToList();
        int index = media.IndexOf(row);
        if (index < 0) return;

        Preview.Release(); // que no suenen dos videos a la vez
        new ViewerWindow(media, index) { Owner = this }.ShowDialog();
        UpdatePreview();
    }

    // ---------- Disco ----------

    static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024;
        return mb < 1024 ? $"{mb:0.#} MB" : $"{mb / 1024:0.##} GB";
    }

    void UpdateDriveInfo()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(svc!.Root)!);
            if (!drive.IsReady) throw new IOException();

            var letter = drive.Name.TrimEnd('\\');
            var label = !string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.VolumeLabel : drive.DriveType switch
            {
                DriveType.Removable => L.T("USB drive", "Unidad USB"),
                DriveType.Network => L.T("Network drive", "Unidad de red"),
                _ => L.T("Local disk", "Disco local"),
            };
            double usedPercent = 100.0 * (drive.TotalSize - drive.TotalFreeSpace) / drive.TotalSize;

            DriveName.Text = $"{label} ({letter})";
            DriveBar.Value = usedPercent;
            // Igual que Windows: la barra se pone roja cuando queda menos del 10 %
            DriveBar.Foreground = new System.Windows.Media.SolidColorBrush(usedPercent >= 90
                ? System.Windows.Media.Color.FromRgb(0xDA, 0x26, 0x26)
                : System.Windows.Media.Color.FromRgb(0x26, 0xA0, 0xDA));
            DriveText.Text = L.T($"{FormatGB(drive.AvailableFreeSpace)} free of {FormatGB(drive.TotalSize)}", $"{FormatGB(drive.AvailableFreeSpace)} disponibles de {FormatGB(drive.TotalSize)}");
            DrivePanel.ToolTip = L.T($"Used: {usedPercent:0.#}%\nFolder: {svc.Root}", $"Usado: {usedPercent:0.#} %\nCarpeta: {svc.Root}");
            // Los archivados siguen ocupando espacio: se muestran aparte
            var archived = svc.Data.Files.Where(f => f.Archived).ToList();
            long archivedBytes = 0;
            foreach (var f in archived)
                try { archivedBytes += new FileInfo(svc.FullPath(f)).Length; } catch { /* ya no está */ }
            ArchivedText.Text = archived.Count == 0 ? ""
                : $"{L.T("Archived", "Archivados")}: {(archived.Count == 1 ? L.T("1 file", "1 archivo") : $"{archived.Count} {L.T("files", "archivos")}")} · {FormatBytes(archivedBytes)}";
            ArchivedText.Visibility = archived.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            DrivePanel.Visibility = Visibility.Visible;
        }
        catch
        {
            DrivePanel.Visibility = Visibility.Collapsed;
        }
    }

    static string FormatGB(long bytes)
    {
        double gb = bytes / (1024.0 * 1024 * 1024);
        if (gb >= 1024) return $"{gb / 1024:0.##} TB";
        return gb >= 100 ? $"{gb:0} GB" : gb >= 10 ? $"{gb:0.#} GB" : $"{gb:0.##} GB";
    }

    // ---------- Etiquetas ----------

    // ---------- Favoritos ----------

    /// <summary>¿La lista está mostrando solo los favoritos? (filtro de etiquetas = solo «Favorito»)</summary>
    bool ShowingFavorites()
    {
        var on = tagFilters.Where(t => t.IsChecked).ToList();
        return FilesView.Visibility == Visibility.Visible && on.Count == 1 && on[0].FileTag.IsFavorite;
    }

    void UpdateFavoritesButton()
    {
        if (svc == null) return;
        var fav = svc.FavoriteTag;
        // Un favorito archivado no cuenta (ni sale) salvo con «Incluir archivados»
        FavoritesCount.Text = (fav == null ? 0 : svc.Data.Files.Count(f => f.TagIds.Contains(fav.Id) && (includeArchived || !f.Archived))).ToString();
        if (ShowingFavorites())
        {
            FavoritesButton.SetResourceReference(BackgroundProperty, "Selected");
            FavoritesButton.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            FavoritesButton.ClearValue(BackgroundProperty);
            FavoritesButton.ClearValue(FontWeightProperty);
        }
    }

    /// <summary>Muestra los favoritos de todas las carpetas; si ya se estaban mostrando, vuelve a ver todo.</summary>
    void Favorites_Click(object sender, RoutedEventArgs e)
    {
        if (svc?.FavoriteTag is not FileTag fav) return;
        if (ShowingFavorites())
        {
            foreach (var t in tagFilters) t.IsChecked = false;
            Refresh();
        }
        else ShowFilesWithTag(fav);
    }

    /// <summary>El botón «Etiquetas» abre o cierra el panel de etiquetas (en lugar de la lista de archivos).</summary>
    void ManageTags_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        if (TagsView.Visibility == Visibility.Visible) ShowFiles();
        else ShowTagsPanel();
    }

    void ShowTagsPanel()
    {
        HidePanels();
        FilesView.Visibility = Visibility.Collapsed;
        TagsView.Visibility = Visibility.Visible;
        TagsButton.SetResourceReference(BackgroundProperty, "Selected");
        TagsButton.SetResourceReference(BorderBrushProperty, "Accent");
        UpdateFavoritesButton();
    }

    /// <summary>El botón «Ideas» abre o cierra el lienzo de ideas (en lugar de la lista de archivos).</summary>
    void Ideas_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        if (IdeasView.Visibility == Visibility.Visible) { ShowFiles(); return; }
        HidePanels();
        FilesView.Visibility = Visibility.Collapsed;
        IdeasView.Visibility = Visibility.Visible;
        IdeasButton.SetResourceReference(BackgroundProperty, "Selected");
        IdeasButton.SetResourceReference(BorderBrushProperty, "Accent");
        UpdateFavoritesButton();
        Preview.Release();
    }

    /// <summary>Oculta los paneles (etiquetas, duplicados, ideas) y quita el resaltado de sus botones.</summary>
    void HidePanels()
    {
        TagsView.Visibility = Visibility.Collapsed;
        DupsView.Visibility = Visibility.Collapsed;
        IdeasView.Visibility = Visibility.Collapsed;
        TagsButton.ClearValue(BackgroundProperty);
        TagsButton.ClearValue(BorderBrushProperty);
        IdeasButton.ClearValue(BackgroundProperty);
        IdeasButton.ClearValue(BorderBrushProperty);
        DupsButton.ClearValue(BackgroundProperty);
        DupsButton.ClearValue(FontWeightProperty);
    }

    void ShowFiles()
    {
        if (FilesView.Visibility == Visibility.Visible) return;
        HidePanels();
        FilesView.Visibility = Visibility.Visible;
        UpdateFavoritesButton();
        FileList.Focus();
    }

    // ---------- Archivos enlazados a ideas ----------

    /// <summary>Los Id de los archivos (las carpetas no se enlazan a ideas).</summary>
    static List<string> FileIds(IEnumerable<FileRow> rows) => rows.Where(r => r.Entry != null).Select(r => r.Entry!.Id).ToList();

    /// <summary>Menú con las ideas (para enlazarles esos archivos) y «Nueva idea con esto».</summary>
    void FillIdeasMenu(ItemsControl menu, List<string> fileIds)
    {
        menu.Items.Clear();
        // Con varias pestañas, las ideas van agrupadas por pestaña (un submenú cada una)
        var tabs = IdeasView.IdeasByTab();
        foreach (var (tabId, tab, ideas) in tabs)
        {
            ItemsControl target = menu;
            if (tabs.Count > 1)
            {
                var sub = new MenuItem { Header = new TextBlock { Text = tab, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis }, Icon = MenuGlyph("\uE737") };
                menu.Items.Add(sub);
                target = sub;
            }
            foreach (var idea in ideas)
            {
                int has = fileIds.Count(idea.Files.Contains);
                var id = idea.Id;
                var title = idea.Title;
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = title, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis }, // texto tal cual (sin teclas de acceso con «_»)
                    Icon = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = ColorUtil.ToBrush(idea.Color) },
                    IsEnabled = has < fileIds.Count,
                    InputGestureText = has == fileIds.Count ? L.T("already in it", "ya está") : has > 0 ? L.T($"{fileIds.Count - has} missing", $"faltan {fileIds.Count - has}") : "",
                };
                item.Click += (_, _) => LinkToIdea(id, title, fileIds);
                target.Items.Add(item);
            }
            if (tabs.Count > 1)
            {
                // Al final de cada pestaña: crear ahí mismo una idea nueva con estos archivos
                if (target.Items.Count > 0) target.Items.Add(new Separator());
                var here = new MenuItem
                {
                    Header = fileIds.Count == 1 ? L.T("New idea with this file", "Nueva idea con este archivo") : L.T($"New idea with these {fileIds.Count} files", $"Nueva idea con estos {fileIds.Count} archivos"),
                    Icon = MenuGlyph("\uE710"),
                };
                here.Click += (_, _) =>
                {
                    if (IdeasView.Visibility != Visibility.Visible) Ideas_Click(IdeasButton, new RoutedEventArgs());
                    IdeasView.NewIdeaWithFiles(fileIds, tabId);
                };
                target.Items.Add(here);
            }
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var create = new MenuItem
        {
            Header = fileIds.Count == 1 ? L.T("New idea with this file", "Nueva idea con este archivo") : L.T($"New idea with these {fileIds.Count} files", $"Nueva idea con estos {fileIds.Count} archivos"),
            Icon = MenuGlyph(""),
        };
        create.Click += (_, _) =>
        {
            if (IdeasView.Visibility != Visibility.Visible) Ideas_Click(IdeasButton, new RoutedEventArgs());
            IdeasView.NewIdeaWithFiles(fileIds);
        };
        menu.Items.Add(create);
    }

    void LinkToIdea(string ideaId, string title, List<string> fileIds)
    {
        int added = IdeasView.AddFiles(ideaId, fileIds);
        StatusText.Text = added == 0 ? L.T($"Already linked to “{title}”.", $"Ya estaba enlazado a «{title}».")
            : added == 1 ? L.T($"1 file linked to “{title}”.", $"1 archivo enlazado a «{title}».")
            : L.T($"{added} files linked to “{title}”.", $"{added} archivos enlazados a «{title}».");
    }

    /// <summary>Vista previa: en qué ideas está el archivo seleccionado (un clic lleva a la idea).</summary>
    void UpdateFileIdeas()
    {
        var rows = SelectedRows();
        var entry = rows.Count == 1 ? rows[0].Entry : null;
        FileIdeasPanel.Visibility = entry != null && svc != null ? Visibility.Visible : Visibility.Collapsed;
        FileIdeasChips.Children.Clear();
        if (entry == null || svc == null) return;
        var ideas = IdeasView.IdeasWithFile(entry.Id);
        FileIdeasNone.Visibility = ideas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var idea in ideas)
        {
            var id = idea.Id;
            var color = ColorUtil.ToBrush(idea.Color);
            var chip = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1.5),
                BorderBrush = color,
                Padding = new Thickness(8, 3, 10, 3),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                ToolTip = IdeasView.TabCount > 1 ? L.T($"Go to this idea (tab “{IdeasView.TabOf(idea.Id)}”)", $"Ir a esta idea (pestaña «{IdeasView.TabOf(idea.Id)}»)") : L.T("Go to this idea", "Ir a esta idea"),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) },
                        new TextBlock { Text = idea.Title, MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            chip.SetResourceReference(Border.BackgroundProperty, "Card");
            chip.MouseLeftButtonUp += (_, _) => GoToIdea(id);
            var menu = new ContextMenu();
            var go = new MenuItem { Header = L.T("Go to the idea", "Ir a la idea"), Icon = MenuGlyph(""), FontWeight = FontWeights.SemiBold };
            go.Click += (_, _) => GoToIdea(id);
            var remove = new MenuItem { Header = L.T("Remove from this idea", "Quitar de esta idea"), Icon = MenuGlyph("") };
            var fileId = entry.Id;
            var title = idea.Title;
            remove.Click += (_, _) =>
            {
                IdeasView.RemoveFiles(id, new[] { fileId });
                StatusText.Text = L.T($"Removed from “{title}” (the file is untouched).", $"Quitado de «{title}» (el archivo no se toca).");
            };
            menu.Items.Add(go);
            menu.Items.Add(remove);
            chip.ContextMenu = menu;
            FileIdeasChips.Children.Add(chip);
        }
    }

    void AddToIdeaButton_Click(object sender, RoutedEventArgs e)
    {
        var ids = FileIds(SelectedRows());
        if (ids.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = AddToIdeaButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        FillIdeasMenu(menu, ids);
        menu.IsOpen = true;
    }

    void GoToIdea(string ideaId)
    {
        if (IdeasView.Visibility != Visibility.Visible) Ideas_Click(IdeasButton, new RoutedEventArgs());
        IdeasView.FocusIdea(ideaId);
    }

    /// <summary>Abre un archivo de una idea (en el visor se pasa entre los archivos de esa idea).</summary>
    void OpenIdeaFile(string fileId, List<string> ideaFileIds)
    {
        if (svc == null) return;
        var files = new Dictionary<string, FileEntry>();
        foreach (var f in svc.Data.Files) files.TryAdd(f.Id, f);
        var tagsById = svc.Data.Tags.ToDictionary(t => t.Id);
        var rows = ideaFileIds.Where(files.ContainsKey).Select(id => files[id])
            .Select(f => new FileRow(f, svc.FullPath(f), f.TagIds.Where(tagsById.ContainsKey).Select(t => tagsById[t]).ToList()))
            .ToList();
        var row = rows.FirstOrDefault(r => r.Entry!.Id == fileId);
        if (row == null) return;
        if (!File.Exists(row.FullPath))
        {
            AppDialog.Show(this, L.T($"“{row.Name}” is not on the disk anymore.", $"«{row.Name}» ya no está en el disco."), "Ideas", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ViewOrOpen(row, rows);
    }

    /// <summary>Va a la carpeta del archivo en la lista y lo selecciona.</summary>
    /// <param name="show">Falso: solo se selecciona en la lista (oculta), para verlo en la vista previa desde el panel de ideas.</param>
    void RevealFile(string fileId, bool show = true)
    {
        if (svc?.Data.Files.FirstOrDefault(f => f.Id == fileId) is not FileEntry f) return;
        FileRow? Find() => ((IEnumerable<FileRow>?)FileList.ItemsSource)?.FirstOrDefault(r => r.Entry?.Id == fileId);
        // Si ya está en la lista tal como está, no se cambia de carpeta ni se quita la búsqueda
        var row = Find();
        if (row == null)
        {
            if (f.Archived && !includeArchived)
            {
                includeArchived = true;
                IncludeArchivedBox.IsChecked = true;
            }
            foreach (var t in tagFilters) t.IsChecked = false;
            SearchBox.TextChanged -= Search_TextChanged;
            SearchBox.Clear();
            SearchHint.Visibility = Visibility.Visible;
            SearchBox.TextChanged += Search_TextChanged;
            NavigateTo(f.Year, Path.GetDirectoryName(f.FileName) ?? "");
            row = Find();
        }
        if (show) ShowFiles();
        if (row == null) return;
        if (FileList.SelectedItems.Count != 1 || FileList.SelectedItem != row)
        {
            FileList.SelectedItems.Clear();
            FileList.SelectedItem = row; // la vista previa se actualiza sola
        }
        FileList.ScrollIntoView(row);
        if (!show) return;
        FileList.UpdateLayout();
        (FileList.ItemContainerGenerator.ContainerFromItem(row) as ListViewItem)?.Focus();
    }

    /// <summary>Se eligió un archivo en la lista de una idea: se ve en la vista previa (con sus etiquetas, nota y botones).</summary>
    void PreviewIdeaFile(string fileId) => RevealFile(fileId, show: false);

    // Arrastrar archivos hasta el botón «Ideas»: tras medio segundo se abre el lienzo para soltarlos sobre una idea
    System.Windows.Threading.DispatcherTimer? ideasSpring;

    void IdeasButton_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(IdeasPanel.FileIdsFormat)) return;
        e.Handled = true;
        e.Effects = DragDropEffects.None;
        if (IdeasView.Visibility == Visibility.Visible) return;
        if (ideasSpring == null)
        {
            ideasSpring = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            ideasSpring.Tick += (_, _) =>
            {
                ideasSpring.Stop();
                if (IdeasView.Visibility != Visibility.Visible) Ideas_Click(IdeasButton, new RoutedEventArgs());
            };
        }
        if (!ideasSpring.IsEnabled) ideasSpring.Start();
        StatusText.Text = L.T("Drag here and wait: the ideas board opens so you can drop them on an idea.",
                              "Arrastra hasta aquí y espera: se abre el lienzo de ideas para soltarlos sobre una idea.");
    }

    void IdeasButton_DragLeave(object sender, DragEventArgs e) => ideasSpring?.Stop();

    // ---------- Duplicados ----------

    void Dups_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null) return;
        if (DupsView.Visibility == Visibility.Visible) { ShowFiles(); return; }
        HidePanels();
        FilesView.Visibility = Visibility.Collapsed;
        DupsView.Visibility = Visibility.Visible;
        DupsButton.SetResourceReference(BackgroundProperty, "Selected");
        DupsButton.FontWeight = FontWeights.SemiBold;
        UpdateFavoritesButton();
        Preview.Release();
        DupsView.Rebuild();
        StartHashing(); // por si hay algo nuevo sin analizar
    }

    CancellationTokenSource? hashCts;
    bool hashAgain;

    /// <summary>
    /// Calcula en segundo plano los hashes que faltan (la primera vez, todos; después, solo lo nuevo o cambiado).
    /// Si ya está corriendo, vuelve a pasar al terminar.
    /// </summary>
    async void StartHashing()
    {
        if (svc == null) return;
        if (hashCts != null) { hashAgain = true; return; }
        var lib = svc;
        var cts = hashCts = new CancellationTokenSource();
        bool changed = false;
        try
        {
            do
            {
                hashAgain = false;
                var items = lib.Data.Files
                    .Select(f => new DupFinder.ScanItem(f, lib.FullPath(f), f.Hash, f.PHash, f.HashSize, f.HashTime))
                    .ToList();
                DupsView.SetScan(true, 0, 0);
                var lastSave = Environment.TickCount64;
                var progress = new Progress<DupFinder.ScanReport>(r =>
                {
                    if (cts.IsCancellationRequested || svc != lib) return;
                    DupsView.SetScan(true, r.Done, r.Total);
                    if (r.Batch.Count == 0) return;
                    var alive = lib.Data.Files.ToHashSet();
                    foreach (var res in r.Batch)
                    {
                        if (!alive.Contains(res.Entry)) continue; // se borró mientras tanto
                        res.Entry.Hash = res.Hash;
                        res.Entry.PHash = res.PHash;
                        res.Entry.HashSize = res.Size;
                        res.Entry.HashTime = res.Time;
                        changed = true;
                    }
                    // Guardar cada tanto, por si se cierra la app a la mitad
                    if (Environment.TickCount64 - lastSave > 10000)
                    {
                        try { lib.Save(); } catch { }
                        lastSave = Environment.TickCount64;
                    }
                });
                await Task.Run(() => DupFinder.Scan(items, progress, cts.Token));
                // Que se apliquen los últimos resultados (llegan a la ventana con prioridad normal)
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            } while (hashAgain && !cts.IsCancellationRequested && svc == lib);
        }
        catch (OperationCanceledException) { }
        catch { /* el análisis no es esencial: se reintenta la próxima vez */ }
        finally
        {
            if (hashCts == cts) hashCts = null;
            if (svc == lib)
            {
                if (changed) { try { lib.Save(); } catch { } }
                DupsView.SetScan(false, 0, 0);
                // Solo se vuelve a comparar todo si el análisis trajo hashes nuevos o cambió la cantidad de archivos
                bool filesChanged = lib.Data.Files.Count != badgeFilesCount;
                if (DupsView.Visibility == Visibility.Visible)
                {
                    if (changed) DupsView.Rebuild();
                    else DupsView.RefreshIfStale();
                }
                else if (changed || filesChanged) UpdateDupsBadge();
            }
        }
    }

    void StopHashing()
    {
        hashCts?.Cancel();
        hashCts = null;
        hashAgain = false;
    }

    /// <summary>Número junto a «Duplicados»: cuántos archivos sobran (copias exactas y parecidos).</summary>
    void UpdateDupsBadge()
    {
        if (svc == null) return;
        var groups = DupFinder.FindGroups(svc.Data.Files, DupFinder.MaxDistance(AppConfig.Load().DupLevel), svc.Data.DupIgnored);
        SetDupsBadge(groups.Sum(g => g.Files.Count - 1));
    }

    /// <summary>Cantidad de archivos cuando se calculó el número por última vez (para no recalcular si no cambió nada).</summary>
    int badgeFilesCount = -1;

    void SetDupsBadge(int extra)
    {
        badgeFilesCount = svc?.Data.Files.Count ?? -1;
        DupsCount.Text = extra.ToString("N0");
        DupsBadge.Visibility = extra > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Pone o quita una etiqueta desde «Duplicados», con las mismas reglas que en la lista.</summary>
    void TagDuplicate(FileEntry file, FileTag tag, bool add)
    {
        if (svc == null) return;
        var all = svc.Data.Tags.ToDictionary(t => t.Id);
        var current = file.TagIds.Where(all.ContainsKey).Select(id => all[id]).ToList();
        bool wasNew = IsNewFile(file);
        var name = Path.GetFileName(file.FileName);
        if (add && !TagRules.CanToggle(current, tag, !wasNew))
        {
            SaveAndRefresh(); // la etiqueta pudo crearse recién
            StatusText.Text = L.T($"“{name}”: ", $"«{name}»: ") + TagRules.BlockReason(tag);
            return;
        }
        file.TagIds = add ? TagRules.Add(file.TagIds, tag, all) : file.TagIds.Where(id => id != tag.Id).ToList();
        if (wasNew) file.Pending = file.TagIds.Count > 0; // sigue en «Nuevos» hasta que se pulse «Confirmar»
        SaveAndRefresh();
        StatusText.Text = add ? L.T($"Tag “{tag.Label}” applied to “{name}”.", $"Etiqueta «{tag.Label}» puesta a «{name}».")
                              : L.T($"Tag “{tag.Label}” removed from “{name}”.", $"Etiqueta «{tag.Label}» quitada de «{name}».");
    }

    /// <summary>Resolver un grupo: los archivos no elegidos van a la papelera de reciclaje y sus etiquetas pasan al que se conserva.</summary>
    void TrashDuplicates(FileEntry keep, List<FileEntry> files)
    {
        if (svc == null) return;
        Preview.Release();
        var tagsById = svc.Data.Tags.ToDictionary(t => t.Id);
        var errors = new List<string>();
        int sent = 0;
        foreach (var f in files)
        {
            try
            {
                svc.Delete(f);
                sent++;
                keep.TagIds = TagRules.Merge(keep.TagIds, f.TagIds, tagsById); // solo las de los que de verdad se borraron
            }
            catch (Exception ex) { errors.Add($"• {Path.GetFileName(f.FileName)}: {ex.Explain()}"); }
        }
        SaveAndRefresh();

        StatusText.Text = sent == 1 ? L.T("1 file sent to the Recycle Bin.", "1 archivo enviado a la papelera de reciclaje.") : L.T($"{sent} files sent to the Recycle Bin.", $"{sent} archivos enviados a la papelera de reciclaje.");
        if (errors.Count > 0)
            AppDialog.Show(this, L.T("Some files could not be sent to the Recycle Bin:\n\n", "Algunos archivos no se pudieron enviar a la papelera:\n\n") + string.Join("\n", errors),
                L.T("Duplicates", "Duplicados"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>Doble clic en una burbuja: lista de archivos filtrada solo por esa etiqueta.</summary>
    void ShowFilesWithTag(FileTag tag)
    {
        foreach (var t in tagFilters) t.IsChecked = t.FileTag.Id == tag.Id;
        SearchBox.Clear();
        showNew = false;
        YearList.SelectedIndex = 0;
        locYear = null;
        locPath = "";
        ShowFiles();
        Refresh();
    }

    /// <summary>El botón «Confirmar» sale cuando lo seleccionado está en «Nuevos».</summary>
    void UpdateConfirmButton(List<FileRow> rows)
    {
        if (svc == null) return;
        var news = rows.Where(IsNewRow).ToList();
        ConfirmPanel.Visibility = news.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (news.Count == 0) return;
        int ready = news.Count(r => r.Tags.Count > 0);
        ConfirmButton.IsEnabled = ready > 0;
        ConfirmButton.Content = ready > 1 ? L.T($"✓  Confirm ({ready})", $"✓  Confirmar ({ready})") : L.T("✓  Confirm", "✓  Confirmar");
        // Siempre una sola línea: si el texto cambiara de alto, las etiquetas de arriba se moverían bajo el mouse
        ConfirmHint.Text = ready == 0 ? L.T("Add tags, then confirm.", "Ponle etiquetas y luego confirma.") : L.T("Leaves “New” once confirmed (Ctrl+Enter).", "Sale de «Nuevos» al confirmar (Ctrl+Enter).");
        ConfirmHint.ToolTip = ConfirmHint.Text;
    }

    // ---------- Etiquetas con un clic (panel derecho, clic derecho y teclas 1-9) ----------

    List<FileTag> SortedTags() => svc!.Data.Tags.OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase).ToList();

    // ---------- Etiquetas sugeridas por tipo de archivo ----------

    record SuggestChoice(string Name, string Label, System.Windows.Media.Brush Brush, string Tip);

    void UpdateSuggestions(List<FileRow> rows)
    {
        // Solo archivos (no carpetas) cuyo tipo tenga sugerencias
        bool known = suggestionsOn && rows.Count > 0 && rows.All(r => !r.IsFolder)
                     && rows.Select(r => TagSuggestions.For(r.FullPath)).Aggregate((IEnumerable<string>?)null,
                            (acc, s) => acc == null ? s : acc.Intersect(s, StringComparer.OrdinalIgnoreCase)).Any();
        SuggestPanel.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        if (!known || svc == null) { SuggestTags.ItemsSource = null; return; }

        var muted = (System.Windows.Media.Brush)FindResource("Muted");
        var list = TagSuggestions.ForRows(rows, svc.Data.Tags)
            .Select(s => new SuggestChoice(s.Name, "+ " + s.Name, s.Existing?.Brush ?? muted,
                s.Existing != null ? L.T($"Apply “{s.Name}”", $"Poner «{s.Name}»") : L.T($"Create the tag “{s.Name}” and apply it", $"Crear la etiqueta «{s.Name}» y ponerla")))
            .ToList();
        SuggestTags.ItemsSource = list;
        SuggestDone.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void SuggestTag_Click(object sender, RoutedEventArgs e)
    {
        if (svc == null || (sender as FrameworkElement)?.DataContext is not SuggestChoice c) return;
        if (sender is UIElement el) { el.ReleaseMouseCapture(); el.ReleaseStylusCapture(); el.ReleaseAllTouchCaptures(); }
        // La del usuario si ya existe (aunque esté escrita distinto); si no, se crea
        var tag = TagSuggestions.Find(c.Name, svc.Data.Tags);
        if (tag == null)
        {
            if (TagNames.Validate(c.Name, svc.Data.Tags) is string problem) { StatusText.Text = problem; return; }
            tag = new FileTag { Name = c.Name, Color = ColorUtil.NextColor(svc.Data.Tags.Count) };
            svc.Data.Tags.Add(tag);
        }
        Dispatcher.BeginInvoke(() => ToggleTag(tag, forceAdd: true), System.Windows.Threading.DispatcherPriority.Input);
    }

    void UpdateQuickTags(List<FileRow> rows)
    {
        if (svc == null) return;
        UpdateSuggestions(rows);
        var tags = SortedTags();
        bool Has(FileTag t) => rows.Count > 0 && rows.All(r => r.Tags.Any(x => x.Id == t.Id));
        // Apagada si a ninguno de los seleccionados se le puede poner (regla de «carpeta»)
        var confirmed = rows.ToDictionary(r => r, r => !IsNewRow(r));
        bool Allowed(FileTag t) => rows.Count == 0 || rows.Any(r => TagRules.CanToggle(r.Tags, t, confirmed[r], r.IsFolder));

        // Si las etiquetas son las mismas, solo se actualiza lo marcado: los botones NO se borran ni se rehacen.
        // (Rehacerlos justo después de un clic deja el mouse o el lápiz de la tableta "pegado" al botón viejo
        //  y los clics siguientes ya no llegan.)
        if (QuickTags.ItemsSource is List<TagChoice> current
            && current.Select(c => c.FileTag.Id).SequenceEqual(tags.Select(t => t.Id))
            && current.Zip(tags).All(p => ReferenceEquals(p.First.FileTag, p.Second)))
        {
            foreach (var c in current) { c.IsChecked = Has(c.FileTag); c.IsEnabled = Allowed(c.FileTag); }
            return;
        }
        QuickTags.ItemsSource = tags.Select((t, i) => new TagChoice(t, Has(t))
            { Hint = i < 9 ? L.T($"Key {i + 1}", $"Tecla {i + 1}") : null, IsEnabled = Allowed(t) }).ToList();
    }

    void QuickTag_Click(object sender, RoutedEventArgs e)
    {
        // Se aplica cuando termina el clic: si los botones se rehacen mientras el botón todavía tiene
        // el mouse "capturado", el mouse se queda pegado a un botón que ya no existe y los clics siguientes no llegan.
        if ((sender as FrameworkElement)?.DataContext is not TagChoice c) return;
        if (sender is UIElement el) { el.ReleaseMouseCapture(); el.ReleaseStylusCapture(); el.ReleaseAllTouchCaptures(); }
        Dispatcher.BeginInvoke(() => ToggleTag(c.FileTag), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Clic derecho → «Etiquetar»: Aplicar o Quitar una etiqueta a todo lo seleccionado.</summary>
    void ListMenu_Opened(object sender, RoutedEventArgs e)
    {
        TagsMenu.Items.Clear();
        IdeasMenu.Items.Clear();
        if (svc == null) return;
        var rows = SelectedRows();
        var fileIds = FileIds(rows);
        IdeasMenu.IsEnabled = fileIds.Count > 0; // las carpetas no se enlazan a ideas
        if (fileIds.Count > 0) FillIdeasMenu(IdeasMenu, fileIds);
        var archFiles = rows.Where(r => !r.IsFolder).ToList();
        ArchiveMenuItem.Header = archFiles.Count > 0 && archFiles.All(r => r.IsArchived) ? L.T("Unarchive", "Desarchivar") : L.T("Archive", "Archivar");
        ArchiveMenuItem.IsEnabled = archFiles.Count > 0;
        TagsMenu.IsEnabled = rows.Count > 0;
        var tags = SortedTags();

        var apply = new MenuItem { Header = L.T("Apply", "Aplicar"), Icon = MenuGlyph("\uE710") };
        foreach (var tag in tags)
        {
            int missing = rows.Count(r => !r.Tags.Any(x => x.Id == tag.Id));
            var item = new MenuItem
            {
                Header = tag.Label,
                InputGestureText = rows.Count > 1 && missing > 0 && missing < rows.Count ? L.T($"{missing} missing", $"faltan {missing}") : "",
                // Apagada si ya la tienen todos o si a ninguno se le puede poner
                IsEnabled = missing > 0 && rows.Any(r => TagRules.CanToggle(r.Tags, tag, !IsNewRow(r), r.IsFolder)),
                Icon = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = tag.Brush },
            };
            item.Click += (_, _) => _ = ApplyTag(tag, true, SelectedRows());
            apply.Items.Add(item);
        }
        apply.IsEnabled = apply.Items.Count > 0;
        TagsMenu.Items.Add(apply);

        var remove = new MenuItem { Header = L.T("Remove", "Quitar"), Icon = MenuGlyph("\uE738") };
        foreach (var tag in tags)
        {
            int has = rows.Count(r => r.Tags.Any(x => x.Id == tag.Id));
            if (has == 0) continue; // solo las que tiene alguno
            var item = new MenuItem
            {
                Header = tag.Label,
                InputGestureText = rows.Count > 1 ? L.T($"{has} of {rows.Count}", $"{has} de {rows.Count}") : "",
                Icon = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = tag.Brush },
            };
            item.Click += (_, _) => _ = ApplyTag(tag, false, SelectedRows());
            remove.Items.Add(item);
        }
        remove.IsEnabled = remove.Items.Count > 0;
        TagsMenu.Items.Add(remove);

        TagsMenu.Items.Add(new Separator());
        var add = new MenuItem { Header = L.T("New tag...", "Nueva etiqueta..."), Icon = MenuGlyph("\uE8EC") };
        add.Click += (_, _) => Dispatcher.BeginInvoke(() => { QuickNewTag.Focus(); });
        TagsMenu.Items.Add(add);
    }

    /// <summary>Ícono de una opción de menú con el estilo «MenuGlyph».</summary>
    TextBlock MenuGlyph(string glyph) => new() { Text = glyph, Style = (Style)FindResource("MenuGlyph") };

    /// <summary>Si no todos los seleccionados tienen la etiqueta, se la pone a todos; si ya la tienen, se la quita.</summary>
    void ToggleTag(FileTag tag, bool? forceAdd = null)
    {
        if (svc == null) return;
        var rows = SelectedRows();
        if (rows.Count == 0) return;
        bool add = forceAdd ?? !rows.All(r => r.Tags.Any(x => x.Id == tag.Id));
        _ = ApplyTag(tag, add, rows);
    }

    /// <summary>Con más elementos que esto, el etiquetado se hace en segundo plano con barra de progreso.</summary>
    const int BackgroundTagThreshold = 1000;

    /// <summary>
    /// Pone (<paramref name="add"/>) o quita la etiqueta a todos los elementos indicados.
    /// Los que ya estaban así no cuentan como modificados.
    /// </summary>
    async Task ApplyTag(FileTag tag, bool add, List<FileRow> rows)
    {
        if (svc == null || rows.Count == 0 || isCopying) return;
        var lib = svc;
        var wereNew = rows.Where(IsNewRow).ToHashSet();
        var all = lib.Data.Tags.ToDictionary(t => t.Id);
        var selectedKeys = SelectedRows().Select(StayKey).ToHashSet();

        // Ya confirmados con «carpeta» (o con otras, si se quiere poner «carpeta»), o carpetas y «Favorito»
        var blocked = add ? rows.Where(r => !TagRules.CanToggle(r.Tags, tag, !wereNew.Contains(r), r.IsFolder)).ToList() : new();
        if (blocked.Count == rows.Count)
        {
            UpdateQuickTags(SelectedRows());
            StatusText.Text = (rows.Count == 1 ? L.T($"“{rows[0].Name}”: ", $"«{rows[0].Name}»: ") : "") + TagRules.BlockReason(tag, blocked.All(r => r.IsFolder));
            return;
        }

        var jobs = rows.Except(blocked).Select(r => (Row: r, Ids: r.Tags.Select(t => t.Id).ToList())).ToList();
        var changedRows = new List<FileRow>();
        void Run(IProgress<int>? progress)
        {
            for (int i = 0; i < jobs.Count; i++)
            {
                var (r, ids) = jobs[i];
                var next = add ? TagRules.Add(ids, tag, all) // «carpeta» va sola
                               : ids.Where(id => id != tag.Id).ToList();
                if (!next.SequenceEqual(ids))
                {
                    if (r.IsFolder) lib.SetFolderTags(r.Year, r.RelativePath, next);
                    else r.Entry!.TagIds = next;
                    changedRows.Add(r);
                }
                if (progress != null && (i % 100 == 0 || i == jobs.Count - 1)) progress.Report(i + 1);
            }
        }

        bool big = jobs.Count > BackgroundTagThreshold;
        if (big)
        {
            // Muchos: en segundo plano, con la app bloqueada y barra de progreso
            SetBusy(true, L.T($"{(add ? "Applying" : "Removing")} “{tag.Label}” {(add ? "to" : "from")} {jobs.Count:N0} items...", $"{(add ? "Poniendo" : "Quitando")} «{tag.Name}» a {jobs.Count:N0} elementos..."));
            CopyProgress.Visibility = Visibility.Visible;
            CopyProgress.IsIndeterminate = false;
            CopyProgress.Maximum = jobs.Count;
            CopyProgress.Value = 0;
            var progress = new Progress<int>(v => CopyProgress.Value = v);
            try
            {
                await Task.Run(() =>
                {
                    Run(progress);
                });
            }
            finally { SetBusy(false); }
        }
        else Run(null);

        // Lo que estaba en «Nuevos» se queda ahí hasta que se pulse «Confirmar»
        MarkPending(changedRows.Where(wereNew.Contains));
        if (changedRows.Count > 0)
        {
            try { lib.Save(); }
            catch (Exception ex) { ShowError(L.T("The changes could not be saved.", "No se pudieron guardar los cambios."), ex); }
        }
        ReloadSidebar();
        RefreshKeepingSelection(selectedKeys);

        int same = jobs.Count - changedRows.Count;
        string text = changedRows.Count == 0
            ? (add ? L.T($"They already had “{tag.Label}”: nothing changed.", $"Ya tenían «{tag.Name}»: no cambió nada.") : L.T($"None of them had “{tag.Label}”: nothing changed.", $"Ninguno tenía «{tag.Name}»: no cambió nada."))
            : (add ? L.T($"Tag “{tag.Label}” applied to {Plural(changedRows.Count)}.", $"Etiqueta «{tag.Name}» puesta a {Plural(changedRows.Count)}.") : L.T($"Tag “{tag.Label}” removed from {Plural(changedRows.Count)}.", $"Etiqueta «{tag.Name}» quitada de {Plural(changedRows.Count)}."))
              + (same > 0 ? L.T($" {Plural(same)} {(add ? "already had it" : "did not have it")}.", $" {Plural(same)} ya {(add ? "la tenían" : "no la tenían")}.") : "");
        text += blocked.Count > 0 && tag.IsFavorite && blocked.All(r => r.IsFolder)
                ? L.T($" Skipped {Plural(blocked.Count)}: folders cannot be favorites.", $" Se omitieron {Plural(blocked.Count)}: las carpetas no pueden ser favoritas.")
            : blocked.Count > 0 ? L.T($" Skipped {Plural(blocked.Count)}: already confirmed, so the current tags must be removed first.", $" Se omitieron {Plural(blocked.Count)}: ya {(blocked.Count == 1 ? "está confirmado" : "están confirmados")} y hay que quitar primero.") : "";
        if (wereNew.Count > 0 && add && changedRows.Count > 0) text += L.T(" Check the ones you want and press “Confirm”.", " Marca las que quieras y pulsa «Confirmar».");
        StatusText.Text = text;
        if (big) AppDialog.Show(this, text, L.T("Tag", "Etiquetar"), MessageBoxButton.OK, MessageBoxImage.Information);
        static string Plural(int n) => n == 1 ? L.T("1 item", "1 elemento") : L.T($"{n:N0} items", $"{n:N0} elementos");
    }

    // ---------- Arrastrar la selección sobre una etiqueta ----------

    const string RowsDragFormat = "databaul.filas";
    Point dragStart;
    bool dragArmed;
    bool deferSelect;     // se pulsó sobre algo ya seleccionado: la selección se decide al soltar
    FileRow? pressedRow;
    List<FileRow>? draggingRows;
    ToggleButton? dropChip;

    void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragArmed = deferSelect = false;
        if (ItemsControl.ContainerFromElement(FileList, e.OriginalSource as DependencyObject) is not ListViewItem item) return;
        dragStart = e.GetPosition(FileList);
        dragArmed = true;
        pressedRow = item.DataContext as FileRow;
        // Con varios seleccionados, pulsar sobre uno de ellos no deshace la selección (así se pueden arrastrar todos)
        if (e.ClickCount == 1 && item.IsSelected && FileList.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            deferSelect = true;
            FileList.Focus();
            e.Handled = true;
        }
    }

    void FileList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(FileList) - dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        dragArmed = deferSelect = false;
        var rows = SelectedRows();
        if (rows.Count == 0 || isCopying) return;
        draggingRows = rows;
        var before = StatusText.Text;
        StatusText.Text = L.T($"Drag {(rows.Count == 1 ? "1 item" : $"{rows.Count} items")} onto a tag to apply it, or onto “Ideas” to link it to an idea.",
            $"Arrastra {(rows.Count == 1 ? "1 elemento" : $"{rows.Count} elementos")} sobre una etiqueta para ponérsela, o sobre «Ideas» para enlazarlo a una idea.");
        var data = new DataObject(RowsDragFormat, rows.Count);
        // Para soltarlos sobre una idea: solo los archivos (las carpetas no se enlazan)
        data.SetData(IdeasPanel.FileIdsFormat, string.Join("\n", rows.Where(r => r.Entry != null).Select(r => r.Entry!.Id)));
        try { DragDrop.DoDragDrop(FileList, data, DragDropEffects.Copy); }
        finally
        {
            draggingRows = null;
            SetDropChip(null);
            if (StatusText.Text.StartsWith(L.T("Drag ", "Arrastra ")) || StatusText.Text.StartsWith(L.T("Drop ", "Suelta "))) StatusText.Text = before;
        }
    }

    void FileList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (deferSelect && pressedRow != null)
        {
            FileList.SelectedItems.Clear();
            FileList.SelectedItem = pressedRow;
        }
        dragArmed = deferSelect = false;
    }

    static ToggleButton? ChipUnder(DragEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d != null && d is not ToggleButton)
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as ToggleButton;
    }

    void SetDropChip(ToggleButton? chip)
    {
        if (dropChip == chip) return;
        if (dropChip != null) dropChip.RenderTransform = null;
        dropChip = chip;
        if (chip != null)
        {
            chip.RenderTransformOrigin = new Point(0.5, 0.5);
            chip.RenderTransform = new System.Windows.Media.ScaleTransform(1.15, 1.15);
        }
    }

    void TagDrop_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RowsDragFormat) || draggingRows == null) return;
        e.Handled = true;
        var chip = ChipUnder(e);
        if (chip?.DataContext is not TagChoice c) { SetDropChip(null); e.Effects = DragDropEffects.None; return; }
        bool any = draggingRows.Any(r => TagRules.CanToggle(r.Tags, c.FileTag, !IsNewRow(r), r.IsFolder));
        SetDropChip(any ? chip : null);
        e.Effects = any ? DragDropEffects.Copy : DragDropEffects.None;
        StatusText.Text = any
            ? L.T($"Drop to apply “{c.FileTag.Label}” to {(draggingRows.Count == 1 ? "1 item" : $"{draggingRows.Count} items")}.",
                $"Suelta para poner «{c.FileTag.Label}» a {(draggingRows.Count == 1 ? "1 elemento" : $"{draggingRows.Count} elementos")}.")
            : TagRules.BlockReason(c.FileTag, draggingRows.All(r => r.IsFolder));
    }

    void TagDrop_DragLeave(object sender, DragEventArgs e) => SetDropChip(null);

    void TagDrop_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RowsDragFormat) || draggingRows == null) return;
        e.Handled = true;
        var chip = ChipUnder(e);
        SetDropChip(null);
        if (chip?.DataContext is not TagChoice c) return;
        var rows = draggingRows;
        // Se aplica cuando termina el arrastre (DoDragDrop todavía está activo aquí)
        Dispatcher.BeginInvoke(() => { _ = ApplyTag(c.FileTag, true, rows); });
    }
    /// <summary>Actualiza la lista y vuelve a seleccionar los elementos indicados (si siguen en ella).</summary>
    void RefreshKeepingSelection(HashSet<string> keys)
    {
        refreshingSelection = true;
        try
        {
            Refresh();
            var again = ((IEnumerable<FileRow>)FileList.ItemsSource).Where(r => keys.Contains(StayKey(r))).ToList();
            foreach (var r in again) FileList.SelectedItems.Add(r);
            if (FileList.SelectedItem != null) FileList.ScrollIntoView(FileList.SelectedItem);
        }
        finally { refreshingSelection = false; }
        UpdatePreview();
    }

    void QuickNewTag_TextChanged(object sender, TextChangedEventArgs e) =>
        QuickNewTagHint.Visibility = QuickNewTag.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    void QuickNewTag_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { QuickNewTag.Clear(); FileList.Focus(); e.Handled = true; return; }
        if (e.Key != Key.Enter || svc == null) return;
        e.Handled = true;
        var name = QuickNewTag.Text.Trim();
        if (name.Length == 0) return;

        // Si ya existe una con ese nombre se usa esa; si no, se crea
        var tag = svc.Data.Tags.FirstOrDefault(t => t.IsNamed(name));
        if (tag == null)
        {
            if (TagNames.Validate(name, svc.Data.Tags) is string problem)
            {
                AppDialog.Show(this, problem, L.T("New tag", "Nueva etiqueta"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            tag = new FileTag { Name = name, Color = ColorUtil.NextColor(svc.Data.Tags.Count) };
            svc.Data.Tags.Add(tag);
        }
        QuickNewTag.Clear();
        if (SelectedRows().Count > 0) ToggleTag(tag, forceAdd: true);
        else SaveAndRefresh();
        FileList.Focus();
    }

    // ---------- Utilidades ----------

    void SaveAndRefresh()
    {
        if (svc == null) return;
        try { svc.Save(); }
        catch (Exception ex) { ShowError(L.T("The changes could not be saved.", "No se pudieron guardar los cambios."), ex); }
        ReloadSidebar();
        Refresh();
        UpdateDriveInfo();
    }

    void ShowError(string message, Exception ex) =>
        AppDialog.Show(this, $"{message}\n\n{ex.Explain()}", "Archivum",
            MessageBoxButton.OK, MessageBoxImage.Error);
}
