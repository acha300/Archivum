using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace OrganizadorArchivos;

/// <summary>
/// Panel «Ideas»: un lienzo donde la persona crea ideas, las mueve y las conecta a mano.
/// Se guardan solas en ideas.json (en la carpeta principal), aparte del índice de los archivos.
/// </summary>
public partial class IdeasPanel : UserControl
{
    const double MinZoom = 0.25, MaxZoom = 2.5;
    const int MaxUndo = 100;

    /// <summary>Lo que se dibuja de cada idea.</summary>
    sealed class NodeView
    {
        public required IdeaNode Node;
        public required Grid Root;
        public required Border Card, Halo;
        /// <summary>Donde va el nombre dentro de la tarjeta (debajo de la foto, si hay): al escribir se cambia por el cuadro de texto.</summary>
        public required Border Slot;
        public required TextBlock Text;
        public required Ellipse Dot;
        /// <summary>Lo que va sobre el borde de abajo: si tiene nota y cuántos archivos.</summary>
        public Border? Badge;
        /// <summary>Desplazamiento de la flotación (solo se ve; la posición guardada no cambia).</summary>
        public readonly TranslateTransform Float = new();
        /// <summary>Fuerza de la flotación: 1 flotando, 0 quieta (mientras se arrastra o se escribe).</summary>
        public double Amp = 1;
        public double PhaseX, PhaseY;
        /// <summary>Velocidad con la que sigue deslizándose tras soltarla (px del lienzo por segundo).</summary>
        public double VelX, VelY;
        public bool Gliding => VelX != 0 || VelY != 0;
        public double Width => Root.ActualWidth > 0 ? Root.ActualWidth : 130;
        public double Height => Root.ActualHeight > 0 ? Root.ActualHeight : 44;
        double Left => Node.X + Float.X;
        double Top => Node.Y + Float.Y;
        public Point Center => new(Left + Width / 2, Top + Height / 2);
        public bool Contains(Point p) => p.X >= Left && p.X <= Left + Width && p.Y >= Top && p.Y <= Top + Height;
    }

    LibraryService? svc;
    IdeaBoard board = new();
    readonly Dictionary<string, NodeView> views = new();
    readonly List<(IdeaLink Link, Line Shown, Line Hit)> lines = new();
    IdeaBook book = new();
    /// <summary>Deshacer y rehacer de cada pestaña.</summary>
    readonly Dictionary<string, (List<string> Undo, List<string> Redo)> history = new();
    (List<string> Undo, List<string> Redo) History => history.TryGetValue(board.Id, out var h) ? h : history[board.Id] = (new(), new());
    List<string> undo => History.Undo;
    List<string> redo => History.Redo;
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly ScaleTransform zoom = new();
    readonly TranslateTransform pan = new();

    /// <summary>Las ideas seleccionadas (Ctrl o Mayús + clic, o un recuadro con Ctrl o Mayús + arrastrar).</summary>
    readonly HashSet<string> picked = new();
    string? primary;
    /// <summary>La idea principal de la selección (la que se ve en el panel lateral). Al asignarla queda solo ella seleccionada.</summary>
    string? selectedNode
    {
        get => primary;
        set { primary = value; picked.Clear(); if (value != null) picked.Add(value); }
    }
    IdeaLink? selectedLink;
    NodeView? editing;
    bool dirty, viewReady;

    enum DragKind { None, Pan, Move, Connect, Box }
    DragKind drag;
    Point dragStart, dragOrigin;
    string? dragNode, dragBefore;
    bool dragMoved;
    /// <summary>Las ideas que se mueven juntas y dónde estaban al empezar a arrastrar.</summary>
    readonly Dictionary<string, Point> dragGroup = new();
    /// <summary>Clic sin mover sobre una idea de un grupo: al soltar queda solo ella seleccionada.</summary>
    bool dragCollapse;
    /// <summary>Lo que ya estaba seleccionado al empezar el recuadro (el recuadro se suma a eso).</summary>
    HashSet<string> boxBase = new();
    NodeView? connectTarget;
    Point rightClickAt;

    public event Action? CloseRequested;
    /// <summary>Abrir un archivo de una idea: su Id y los de todos los archivos de esa idea (para pasar de uno a otro en el visor).</summary>
    public event Action<string, List<string>>? OpenFileRequested;
    /// <summary>Mostrar un archivo en la lista de archivos.</summary>
    public event Action<string>? ShowFileRequested;
    /// <summary>Se eligió un archivo en la lista de la idea (para verlo en la vista previa).</summary>
    public event Action<string>? FileSelected;
    /// <summary>Cambiaron las ideas o sus archivos (la vista previa muestra en qué ideas está cada archivo).</summary>
    public event Action? LinksChanged;

    /// <summary>Formato del arrastre desde la lista: los Id de los archivos, uno por línea.</summary>
    public const string FileIdsFormat = "archivum.archivos";

    public IdeasPanel()
    {
        InitializeComponent();
        NoteBox.MaxLength = IdeaNode.MaxNoteLength;
        var t = new TransformGroup();
        t.Children.Add(zoom);
        t.Children.Add(pan);
        World.RenderTransform = t;
        PaintDots();
        Theme.Current.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(() => { PaintDots(); foreach (var v in views.Values) if (v.Card.Effect is DropShadowEffect s) s.Opacity = ShadowOpacity; });
        saveTimer.Tick += (_, _) => Save();
        toastTimer.Tick += (_, _) => HideToast();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                drawerKey = null; // los archivos pudieron cambiar de nombre o de lugar mientras tanto
                UpdateDrawer();
                Dispatcher.BeginInvoke(() => { EnsureView(); Surface.Focus(); }, DispatcherPriority.Loaded);
                StartFloating();
            }
            else { CommitEdit(); Flush(); StopFloating(); }
        };
        Surface.SizeChanged += (_, _) => { if (IsVisible) EnsureView(); };
        // Al cambiar el zoom, las ideas se vuelven a dibujar nítidas cuando se deja de girar la rueda
        cacheTimer.Tick += (_, _) => UpdateCacheScale();
        zoom.Changed += (_, _) => { cacheTimer.Stop(); cacheTimer.Start(); };
        Loaded += (_, _) => UpdateCacheScale();
    }

    // ---------- Datos ----------

    public void Bind(LibraryService s)
    {
        CommitEdit();
        Flush();
        svc = s;
        noteNode = null; // la nota del cuadro era de la biblioteca anterior
        history.Clear();
        closedTab = null;
        selectedNode = null;
        selectedLink = null;
        photoCache.Clear();
        book = IdeaBook.Load(s.Root, out var problem);
        foreach (var b in book.Boards) EnsureOneIdea(b);
        board = book.Current;
        ShowTabs();
        viewReady = false;
        Rebuild();
        if (IsVisible) EnsureView();
        if (problem != null) ShowToast(problem);
    }

    /// <summary>Guarda ya lo pendiente (al cerrar la app, cambiar de biblioteca o salir del panel).</summary>
    public void Flush()
    {
        CommitEdit(); // por si se estaba escribiendo un nombre o una nota
        Save();
    }

    void Save()
    {
        saveTimer.Stop();
        if (!dirty || svc == null) return;
        try
        {
            book.Save(svc.Root);
            dirty = false;
        }
        catch (Exception ex)
        {
            ShowToast(L.T("The ideas could not be saved. ", "No se pudieron guardar las ideas. ") + ex.Explain());
        }
    }

    void MarkDirty()
    {
        dirty = true;
        saveTimer.Stop();
        saveTimer.Start();
    }

    /// <summary>Anota el estado anterior a un cambio, para poder deshacerlo.</summary>
    void Remember(string before)
    {
        undo.Add(before);
        if (undo.Count > MaxUndo) undo.RemoveAt(0);
        redo.Clear();
        HideToast();
    }

    void Undo()
    {
        if (undo.Count == 0) return;
        CommitEdit();
        redo.Add(board.Snapshot());
        board.Restore(undo[^1]);
        undo.RemoveAt(undo.Count - 1);
        AfterRestore();
    }

    void Redo()
    {
        if (redo.Count == 0) return;
        CommitEdit();
        undo.Add(board.Snapshot());
        board.Restore(redo[^1]);
        redo.RemoveAt(redo.Count - 1);
        AfterRestore();
    }

    void AfterRestore()
    {
        if (selectedNode != null && board.Node(selectedNode) == null) selectedNode = null;
        selectedLink = null;
        HideToast();
        Rebuild();
        MarkDirty();
    }

    // ---------- Dibujo ----------

    void Rebuild()
    {
        StopGliding();
        editing = null;
        fileLookup = null; // los archivos de la biblioteca pudieron cambiar
        views.Clear();
        lines.Clear();
        NodesLayer.Children.Clear();
        LinksLayer.Children.Clear();
        foreach (var n in board.Nodes)
        {
            var v = MakeNode(n);
            views[n.Id] = v;
            NodesLayer.Children.Add(v.Root);
        }
        foreach (var l in board.Links) AddLine(l);
        if (selectedLink != null && !board.Links.Contains(selectedLink)) selectedLink = null;
        picked.RemoveWhere(id => !views.ContainsKey(id));
        if (primary == null || !picked.Contains(primary)) primary = picked.FirstOrDefault();
        ShowSelection();
        EmptyHint.Visibility = board.Nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLines();
        UpdateMatches();
        LinksChanged?.Invoke();
    }

    NodeView MakeNode(IdeaNode n)
    {
        var color = ColorUtil.ToBrush(n.Color);
        var text = new TextBlock
        {
            Text = n.Title,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            MaxWidth = 220,
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Text");
        var slot = new Border { Child = text };
        var content = new StackPanel();
        var photo = PhotoFor(n);
        if (photo != null) content.Children.Add(photo);
        content.Children.Add(slot);
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(2),
            BorderBrush = color,
            Padding = photo != null ? new Thickness(8, 8, 8, 10) : new Thickness(16, 10, 16, 10),
            MinWidth = 110,
            Child = content,
        };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        var halo = new Border
        {
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(2),
            Margin = new Thickness(-5),
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
        };
        halo.SetResourceReference(Border.BorderBrushProperty, "Accent");
        var dot = new Ellipse
        {
            Width = 14,
            Height = 14,
            Fill = color,
            StrokeThickness = 2,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, -7, 0),
            Cursor = Cursors.Cross,
            Visibility = Visibility.Hidden,
            ToolTip = L.T("Drag to another idea to connect them", "Arrastra hasta otra idea para conectarlas"),
        };
        dot.SetResourceReference(Shape.StrokeProperty, "Card");
        var root = new Grid { Cursor = Cursors.Hand };
        root.Children.Add(halo);
        root.Children.Add(card);
        root.Children.Add(dot);
        Canvas.SetLeft(root, n.X);
        Canvas.SetTop(root, n.Y);

        // Sombra suave debajo de la tarjeta: con la flotación parece que la idea está suspendida
        card.Effect = new DropShadowEffect { Color = Colors.Black, Direction = 270, ShadowDepth = 8, BlurRadius = 18, Opacity = ShadowOpacity };
        // La idea (con su sombra) se dibuja una vez en una imagen; al flotar solo se mueve esa imagen
        root.CacheMode = nodeCache;

        var v = new NodeView { Node = n, Root = root, Card = card, Halo = halo, Slot = slot, Text = text, Dot = dot };
        root.RenderTransform = v.Float;
        ShowBadge(v);
        // Cada idea flota a su propio ritmo (fijo según su Id, para que no salte al redibujar)
        var seed = 0;
        foreach (var ch in n.Id) seed = seed * 31 + ch;
        var rnd = new Random(seed);
        v.PhaseX = rnd.NextDouble() * Math.PI * 2;
        v.PhaseY = rnd.NextDouble() * Math.PI * 2;
        if (floatClock.IsRunning) ApplyFloat(v, floatClock.Elapsed.TotalSeconds);
        root.MouseEnter += (_, _) => dot.Visibility = Visibility.Visible;
        root.MouseLeave += (_, _) => { if (selectedNode != n.Id) dot.Visibility = Visibility.Hidden; };
        root.MouseLeftButtonDown += (_, e) => Node_MouseLeftButtonDown(v, e);
        dot.MouseLeftButtonDown += (_, e) => Dot_MouseLeftButtonDown(v, e);
        root.PreviewMouseRightButtonDown += (_, _) =>
        {
            CommitEdit();
            if (picked.Count > 1 && picked.Contains(n.Id)) { primary = n.Id; ShowSelection(); } // el menú es para todo el grupo
            else Select(n.Id, null);
        };
        root.SizeChanged += (_, _) => UpdateLines();
        // El menú (con su cuadrícula de colores) se arma la primera vez que se abre, no al dibujar
        root.ContextMenuOpening += (_, _) => root.ContextMenu ??= NodeMenu(v);
        return v;
    }

    /// <summary>Pone (o quita) el distintivo de la tarjeta: un papelito si tiene nota y un clip con el número de archivos.
    /// Con el mouse encima de la idea se lee la nota.</summary>
    void ShowBadge(NodeView v)
    {
        var n = v.Node;
        if (v.Badge != null) v.Root.Children.Remove(v.Badge);
        v.Badge = null;
        v.Root.ToolTip = n.Note.Length == 0 ? null : new TextBlock
        {
            Text = n.Note.Length > 400 ? n.Note[..400].TrimEnd() + "…" : n.Note,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 320,
        };
        if (n.Files.Count == 0 && n.Note.Length == 0) return;
        var fg = TagBubbles.IsLight(n.Color) ? new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)) : Brushes.White;
        TextBlock Icon(string glyph, double left) => new()
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 10,
            Foreground = fg,
            Margin = new Thickness(left, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 15 };
        if (n.Note.Length > 0) row.Children.Add(Icon("\uE70B", 0));
        if (n.Files.Count > 0)
        {
            row.Children.Add(Icon("\uE723", n.Note.Length > 0 ? 8 : 0));
            row.Children.Add(new TextBlock { Text = n.Files.Count.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = fg, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        v.Badge = new Border
        {
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(7, 1, 7, 1),
            Background = ColorUtil.ToBrush(n.Color),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 12, -9),
            IsHitTestVisible = false,
            Child = row,
        };
        v.Root.Children.Insert(v.Root.Children.IndexOf(v.Dot), v.Badge);
    }

    ContextMenu NodeMenu(NodeView v)
    {
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = L.T("Rename", "Cambiar nombre"), InputGestureText = "F2", Icon = Glyph("") };
        rename.Click += (_, _) => StartEdit(v.Node.Id);
        // Color: una cuadrícula de 9 por fila (arriba los tonos apagados, abajo los vivos; cada fila acaba en dorado)
        var colors = new MenuItem { Header = L.T("Color", "Color"), Icon = Glyph("") };
        var grid = new WrapPanel { Width = ColorUtil.PerRow * 28, Margin = new Thickness(-6, 2, 0, 2) };
        var rings = new List<(string Hex, Ellipse Ring)>();
        foreach (var hex in ColorUtil.AllColors)
        {
            var ring = new Ellipse { Width = 24, Height = 24, StrokeThickness = 2 };
            ring.SetResourceReference(Shape.StrokeProperty, "Text");
            var swatch = new Grid { Width = 28, Height = 28, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = hex };
            swatch.Children.Add(ring);
            swatch.Children.Add(new Ellipse { Width = 18, Height = 18, Fill = ColorUtil.ToBrush(hex) });
            swatch.MouseLeftButtonUp += (_, _) => { menu.IsOpen = false; SetColor(Targets(v), hex); };
            rings.Add((hex, ring));
            grid.Children.Add(swatch);
        }
        colors.Items.Add(new MenuItem { Header = grid, StaysOpenOnClick = true, Padding = new Thickness(0) });
        var note = new MenuItem { Icon = Glyph("\uE70B") };
        note.Click += (_, _) => WriteNote(v.Node.Id);
        var delete = new MenuItem { Header = L.T("Delete idea", "Eliminar idea"), InputGestureText = L.T("Del", "Supr"), Icon = Glyph("") };
        delete.SetResourceReference(ForegroundProperty, "Danger");
        delete.Click += (_, _) => DeleteNodes(Targets(v));
        menu.Items.Add(rename);
        menu.Items.Add(colors);
        menu.Items.Add(note);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        menu.Opened += (_, _) =>
        {
            foreach (var (hex, ring) in rings)
                ring.Visibility = string.Equals(hex, v.Node.Color, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Hidden;
            note.Header = v.Node.Note.Length == 0 ? L.T("Add a note", "Añadir nota") : L.T("Edit the note", "Editar la nota");
            var group = Targets(v);
            delete.Header = group.Count > 1 ? L.T($"Delete {group.Count} ideas", $"Eliminar {group.Count} ideas") : L.T("Delete idea", "Eliminar idea");
            colors.Header = group.Count > 1 ? L.T($"Color ({group.Count} ideas)", $"Color ({group.Count} ideas)") : L.T("Color", "Color");
            // La última idea no se puede borrar
            bool last = group.Count >= board.Nodes.Count;
            delete.IsEnabled = !last;
            delete.ToolTip = last ? L.T("There is always at least one idea.", "Siempre queda al menos una idea.") : null;
            ToolTipService.SetShowOnDisabled(delete, true);
        };
        return menu;
    }

    TextBlock Glyph(string g)
    {
        var t = new TextBlock { Text = g };
        t.SetResourceReference(StyleProperty, "MenuGlyph");
        return t;
    }

    void AddLine(IdeaLink l)
    {
        var shown = new Line { StrokeThickness = 2, IsHitTestVisible = false, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        var hit = new Line { StrokeThickness = 12, Stroke = Brushes.Transparent, Cursor = Cursors.Hand };
        hit.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            CommitEdit();
            Surface.Focus();
            Select(null, l);
        };
        hit.PreviewMouseRightButtonDown += (_, _) => { CommitEdit(); Select(null, l); };
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = L.T("Remove connection", "Quitar conexión"), InputGestureText = L.T("Del", "Supr"), Icon = Glyph("") };
        remove.Click += (_, _) => DeleteLink(l);
        menu.Items.Add(remove);
        hit.ContextMenu = menu;
        LinksLayer.Children.Add(shown);
        LinksLayer.Children.Add(hit);
        lines.Add((l, shown, hit));
    }

    void UpdateLines()
    {
        foreach (var (l, shown, hit) in lines)
        {
            if (!views.TryGetValue(l.From, out var a) || !views.TryGetValue(l.To, out var b)) continue;
            var p = a.Center;
            var q = b.Center;
            foreach (var line in new[] { shown, hit })
            {
                line.X1 = p.X; line.Y1 = p.Y;
                line.X2 = q.X; line.Y2 = q.Y;
            }
        }
    }

    // ---------- Fotos en las ideas ----------

    const double PhotoW = 136, PhotoH = 82;
    /// <summary>Miniaturas ya leídas (null = no se pudo leer), para no leer el disco cada vez que se redibuja.</summary>
    readonly Dictionary<string, ImageSource?> photoCache = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Task<ImageSource?>> photoLoads = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, FileEntry>? fileLookup;

    /// <summary>
    /// Los archivos de la idea que pueden verse en pequeño (fotos, dibujos, videos, PDF, documentos,
    /// modelos de Blender y 3D), en el orden en que se enlazaron. El audio y lo demás no tienen imagen.
    /// </summary>
    List<string> PhotosOf(IdeaNode n)
    {
        if (svc == null || n.Files.Count == 0) return new();
        return n.Files.Select(FileOf).OfType<FileEntry>()
            .Select(f => svc.FullPath(f)).Where(HasPicture).ToList();
    }

    static bool HasPicture(string path) => MediaViewer.GetKind(path) is MediaKind.Image or MediaKind.Paint or MediaKind.Video
        or MediaKind.Pdf or MediaKind.Document or MediaKind.Blend or MediaKind.Model3D;

    /// <summary>El archivo de la biblioteca con ese Id (null si ya no está).</summary>
    FileEntry? FileOf(string id)
    {
        if (svc == null) return null;
        if (fileLookup == null)
        {
            fileLookup = new();
            foreach (var f in svc.Data.Files) fileLookup.TryAdd(f.Id, f);
        }
        return fileLookup.GetValueOrDefault(id);
    }

    /// <summary>
    /// La primera imagen de la idea, en pequeño, arriba de su nombre (con «+N» si hay más archivos con imagen).
    /// Si un archivo no trae imagen (un documento sin miniatura, por ejemplo) se prueba el siguiente;
    /// si ninguno la trae, el recuadro desaparece. Null si la idea no tiene archivos con imagen.
    /// </summary>
    FrameworkElement? PhotoFor(IdeaNode n)
    {
        var photos = PhotosOf(n);
        if (photos.Count == 0) return null;
        var frame = new Border
        {
            Width = PhotoW,
            Height = PhotoH,
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "Hover");
        // Mientras carga: el ícono de foto
        var icon = new TextBlock { Text = "\uEB9F", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        frame.Child = icon;
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8), IsHitTestVisible = false };
        grid.Children.Add(frame);
        if (photos.Count > 1)
        {
            grid.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(0, 0, 6, 6),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = $"+{photos.Count - 1}", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold },
            });
        }
        void Show(ImageSource img)
        {
            frame.Child = null;
            frame.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        }
        // Se prueban los archivos en orden hasta encontrar uno con imagen
        void Try(int i)
        {
            if (i >= photos.Count) { grid.Visibility = Visibility.Collapsed; return; }
            var path = photos[i];
            if (photoCache.TryGetValue(path, out var cached))
            {
                if (cached != null) Show(cached); else Try(i + 1);
                return;
            }
            if (!photoLoads.TryGetValue(path, out var load))
            {
                load = Task.Run(() => LoadPhoto(path));
                photoLoads[path] = load;
            }
            load.ContinueWith(t =>
            {
                photoLoads.Remove(path);
                var img = t.IsCompletedSuccessfully ? t.Result : null;
                photoCache[path] = img;
                if (img != null) Show(img); else Try(i + 1);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        Try(0);
        return grid;
    }

    /// <summary>La imagen pequeña del archivo según su tipo (null si no trae ninguna). Corre en segundo plano.</summary>
    static async Task<ImageSource?> LoadPhoto(string path)
    {
        const int Size = 320;
        System.Windows.Media.Imaging.BitmapSource? img = null;
        try
        {
            using (DupFinder.Hold())
            {
                switch (MediaViewer.GetKind(path))
                {
                    case MediaKind.Image:
                        try { img = MediaViewer.LoadImage(path, Size); }
                        catch { img = DocFile.ShellThumbnail(path, Size); }
                        break;
                    case MediaKind.Paint: img = PaintFile.Load(path, Size); break;
                    case MediaKind.Pdf:
                        var doc = await DocFile.OpenPdfAsync(path);
                        if (doc.PageCount > 0) img = await DocFile.RenderPdfPageAsync(doc, 0, Size);
                        break;
                    case MediaKind.Blend: img = BlendFile.LoadThumbnail(path) ?? DocFile.ShellThumbnail(path, Size); break;
                    case MediaKind.Document: img = DocFile.LoadThumbnail(path, Size); break;
                    default: img = DocFile.ShellThumbnail(path, Size); break; // videos y modelos 3D: la miniatura de Windows
                }
            }
        }
        catch { img = null; }
        if (img is { IsFrozen: false, CanFreeze: true }) img.Freeze();
        return img;
    }

    // ---------- Flotación ----------

    const double FloatY = 5, FloatX = 2.5;          // cuánto suben/bajan y se mecen (en px del lienzo)
    const double PeriodY = 3.6, PeriodX = 5.3;      // segundos por vaivén
    readonly System.Diagnostics.Stopwatch floatClock = new();
    double lastFrame;

    static double ShadowOpacity => Theme.Current.IsDark ? 0.6 : 0.26;

    void StartFloating()
    {
        if (floatClock.IsRunning) return;
        floatClock.Start();
        CompositionTarget.Rendering += Float_Frame;
    }

    void StopFloating()
    {
        StopGliding();
        if (!floatClock.IsRunning) return;
        CompositionTarget.Rendering -= Float_Frame;
        floatClock.Stop();
    }

    void Float_Frame(object? sender, EventArgs e)
    {
        var t = floatClock.Elapsed.TotalSeconds;
        // Basta con unos 60 cuadros por segundo (las pantallas de 120 o 144 Hz pedirían el doble)
        if (t - lastFrame < 1 / 62.0) return;
        var dt = Math.Clamp(t - lastFrame, 0, 0.1);
        lastFrame = t;
        Glide(dt);
        foreach (var v in views.Values)
        {
            // Quieta mientras se arrastra, se conecta o se escribe; más calmada con el mouse encima
            var held = v == editing || (drag == DragKind.Connect && v.Node.Id == dragNode) || (drag == DragKind.Move && dragGroup.ContainsKey(v.Node.Id));
            var target = held ? 0 : v.Root.IsMouseOver ? 0.35 : 1;
            v.Amp += (target - v.Amp) * Math.Min(1, dt * 6);
            ApplyFloat(v, t);
        }
        UpdateLines();
    }

    // ---------- Inercia: al soltar una idea sigue un poco con el impulso que llevaba ----------

    /// <summary>Encendida o apagada desde Ajustes.</summary>
    public bool Inertia { get; set; } = true;

    const double GlideKeep = 0.6;        // cuánto del impulso conserva al soltarla
    const double GlideMax = 2200;        // tope de velocidad (px/s)
    const double GlideFriction = 4.5;    // frenado (más alto = se detiene antes)
    const double GlideMin = 25;          // por debajo de esto se queda quieta
    readonly List<(double T, Point P)> moveSamples = new();

    void SampleMove(Point world)
    {
        var t = floatClock.Elapsed.TotalSeconds;
        moveSamples.Add((t, world));
        moveSamples.RemoveAll(s => t - s.T > 0.1); // solo los últimos 100 ms
    }

    void Launch(List<NodeView> group)
    {
        if (!Inertia || moveSamples.Count < 2) return;
        var now = floatClock.Elapsed.TotalSeconds;
        var (t0, p0) = moveSamples[0];
        var (t1, p1) = moveSamples[^1];
        // Si se quedó quieto un momento antes de soltar, no hay impulso
        if (now - t1 > 0.06 || t1 - t0 < 0.015) return;
        double vx = (p1.X - p0.X) / (t1 - t0) * GlideKeep, vy = (p1.Y - p0.Y) / (t1 - t0) * GlideKeep;
        var speed = Math.Sqrt(vx * vx + vy * vy);
        if (speed < GlideMin * 4) return;
        if (speed > GlideMax) { vx *= GlideMax / speed; vy *= GlideMax / speed; }
        foreach (var v in group) { v.VelX = vx; v.VelY = vy; } // el grupo sigue junto
    }

    void Glide(double dt)
    {
        if (dt <= 0) return;
        bool settled = false;
        var decay = Math.Exp(-GlideFriction * dt);
        foreach (var v in views.Values)
        {
            if (!v.Gliding) continue;
            v.Node.X += v.VelX * dt;
            v.Node.Y += v.VelY * dt;
            v.VelX *= decay;
            v.VelY *= decay;
            if (Math.Sqrt(v.VelX * v.VelX + v.VelY * v.VelY) < GlideMin)
            {
                v.VelX = v.VelY = 0;
                v.Node.X = Math.Round(v.Node.X);
                v.Node.Y = Math.Round(v.Node.Y);
                settled = true;
            }
            Canvas.SetLeft(v.Root, v.Node.X);
            Canvas.SetTop(v.Root, v.Node.Y);
        }
        if (settled) MarkDirty();
    }

    /// <summary>Detiene en seco cualquier idea que se esté deslizando (y guarda dónde quedó).</summary>
    void StopGliding()
    {
        bool any = false;
        foreach (var v in views.Values)
        {
            if (!v.Gliding) continue;
            v.VelX = v.VelY = 0;
            v.Node.X = Math.Round(v.Node.X);
            v.Node.Y = Math.Round(v.Node.Y);
            Canvas.SetLeft(v.Root, v.Node.X);
            Canvas.SetTop(v.Root, v.Node.Y);
            any = true;
        }
        if (any) MarkDirty();
    }

    void ApplyFloat(NodeView v, double t)
    {
        v.Float.X = Math.Round(FloatX * v.Amp * Math.Sin(t * 2 * Math.PI / PeriodX + v.PhaseX), 2);
        v.Float.Y = Math.Round(FloatY * v.Amp * Math.Sin(t * 2 * Math.PI / PeriodY + v.PhaseY), 2);
        // La sombra no cambia al flotar: cambiarla obligaba a redibujar cada idea en cada cuadro
    }

    /// <summary>Imagen compartida por todas las ideas. Se dibuja a la escala del zoom para que el texto se vea nítido.</summary>
    readonly BitmapCache nodeCache = new() { SnapsToDevicePixels = true };
    readonly DispatcherTimer cacheTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

    void UpdateCacheScale()
    {
        cacheTimer.Stop();
        double dpi = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var scale = Math.Round(Math.Clamp(zoom.ScaleX * dpi, 0.5, 4), 2);
        if (nodeCache.RenderAtScale != scale) nodeCache.RenderAtScale = scale;
    }

    void Select(string? node, IdeaLink? link)
    {
        selectedNode = node;
        selectedLink = link;
        ShowSelection();
    }

    void ShowSelection()
    {
        foreach (var v in views.Values)
        {
            bool on = picked.Contains(v.Node.Id);
            v.Halo.Visibility = on ? Visibility.Visible : Visibility.Hidden;
            v.Dot.Visibility = v.Node.Id == selectedNode || v.Root.IsMouseOver ? Visibility.Visible : Visibility.Hidden;
            Panel.SetZIndex(v.Root, on ? 1 : 0);
            if (v == dropTarget) v.Halo.Visibility = Visibility.Visible;
        }
        UpdateDrawer();
        foreach (var (l, shown, _) in lines)
        {
            bool on = ReferenceEquals(l, selectedLink);
            shown.SetResourceReference(Shape.StrokeProperty, on ? "Accent" : "Muted");
            shown.StrokeThickness = on ? 3 : 2;
            shown.Opacity = on ? 1 : 0.7;
        }
    }

    // ---------- Cambios ----------

    /// <summary>Crea una idea con su centro en <paramref name="center"/> y deja escribir su nombre.</summary>
    void AddNode(Point center, string? connectFrom = null, IEnumerable<string>? files = null)
    {
        CommitEdit();
        var before = board.Snapshot();
        var n = new IdeaNode
        {
            Title = L.T("New idea", "Nueva idea"),
            Color = connectFrom != null && board.Node(connectFrom) is { } parent ? parent.Color : ColorUtil.NextColor(board.Nodes.Count),
            X = Math.Round(center.X - 65),
            Y = Math.Round(center.Y - 22),
            Files = files?.Distinct().ToList() ?? new(),
        };
        board.Nodes.Add(n);
        if (connectFrom != null) board.Links.Add(new IdeaLink { From = connectFrom, To = n.Id });
        Remember(before);
        selectedNode = n.Id;
        selectedLink = null;
        Rebuild();
        MarkDirty();
        StartEdit(n.Id);
    }

    void Connect(string a, string b)
    {
        if (a == b || board.Links.Any(l => l.Joins(a, b))) return;
        var before = board.Snapshot();
        var l = new IdeaLink { From = a, To = b };
        board.Links.Add(l);
        Remember(before);
        selectedNode = null;
        selectedLink = l;
        Rebuild();
        MarkDirty();
    }

    /// <summary>El lienzo nunca queda vacío: si no hay ideas, pone una en el centro.
    /// No se guarda hasta que se cambie algo, así no crea ideas.json en bibliotecas donde no se usan las ideas.</summary>
    static void EnsureOneIdea(IdeaBoard board)
    {
        if (board.Nodes.Count > 0) return;
        board.Links.Clear();
        board.Zoom = 0; // que la vista se centre en ella
        board.Nodes.Add(new IdeaNode
        {
            Title = L.T("Main idea", "Idea principal"),
            Color = ColorUtil.NextColor(0),
            X = -65,
            Y = -22,
        });
    }

    void DeleteNode(string id)
    {
        CommitEdit();
        var n = board.Node(id);
        if (n == null) return;
        if (board.Nodes.Count == 1)
        {
            ShowToast(L.T("There is always at least one idea. You can rename it instead.",
                          "Siempre queda al menos una idea. Puedes cambiarle el nombre."));
            return;
        }
        var before = board.Snapshot();
        board.Nodes.Remove(n);
        board.Links.RemoveAll(l => l.From == id || l.To == id);
        Remember(before);
        if (selectedNode == id) selectedNode = null;
        Rebuild();
        MarkDirty();
        ShowToast(L.T($"“{n.Title}” deleted.", $"«{n.Title}» eliminada."), canUndo: true);
    }

    /// <summary>Elimina varias ideas de una vez (se puede deshacer). Siempre queda al menos una.</summary>
    void DeleteNodes(List<string> ids)
    {
        CommitEdit();
        ids = ids.Where(id => board.Node(id) != null).Distinct().ToList();
        if (ids.Count == 0) return;
        if (ids.Count == 1) { DeleteNode(ids[0]); return; }
        if (ids.Count >= board.Nodes.Count)
        {
            ShowToast(L.T("There is always at least one idea. Leave one unselected.",
                          "Siempre queda al menos una idea. Deja una sin seleccionar."));
            return;
        }
        var before = board.Snapshot();
        board.Nodes.RemoveAll(n => ids.Contains(n.Id));
        board.Links.RemoveAll(l => ids.Contains(l.From) || ids.Contains(l.To));
        Remember(before);
        selectedNode = null;
        Rebuild();
        MarkDirty();
        ShowToast(L.T($"{ids.Count} ideas deleted.", $"{ids.Count} ideas eliminadas."), canUndo: true);
    }

    void DeleteLink(IdeaLink l)
    {
        if (!board.Links.Contains(l)) return;
        var before = board.Snapshot();
        board.Links.Remove(l);
        Remember(before);
        selectedLink = null;
        Rebuild();
        MarkDirty();
        ShowToast(L.T("Connection removed.", "Conexión quitada."), canUndo: true);
    }

    /// <summary>A qué ideas se aplica el menú de una idea: a todo el grupo si es parte de la selección.</summary>
    List<string> Targets(NodeView v) => picked.Count > 1 && picked.Contains(v.Node.Id) ? picked.ToList() : new() { v.Node.Id };

    void SetColor(string id, string hex) => SetColor(new List<string> { id }, hex);

    void SetColor(List<string> ids, string hex)
    {
        var nodes = ids.Select(board.Node).OfType<IdeaNode>().Where(n => n.Color != hex).ToList();
        if (nodes.Count == 0) return;
        var before = board.Snapshot();
        foreach (var n in nodes) n.Color = hex;
        Remember(before);
        Rebuild();
        MarkDirty();
    }

    // ---------- Escribir el nombre ----------

    void StartEdit(string id)
    {
        CommitEdit();
        // Tras crear la idea, el recuadro todavía no está en pantalla: se espera a que se dibuje
        Dispatcher.BeginInvoke(() =>
        {
            CommitEdit(); // por si mientras tanto se empezó a escribir en otra
            if (!views.TryGetValue(id, out var v)) return;
            var box = new TextBox
            {
                Text = v.Node.Title,
                MinWidth = 90,
                MaxWidth = 220,
                MaxLength = 200,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Padding = new Thickness(0),
            };
            box.SetResourceReference(ForegroundProperty, "Text");
            box.SetResourceReference(TextBox.CaretBrushProperty, "Text");
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { CommitEdit(); Surface.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { CancelEdit(); Surface.Focus(); e.Handled = true; }
            };
            box.LostKeyboardFocus += (_, _) => { if (editing == v) CommitEdit(); };
            editing = v;
            selectedNode = id;
            ShowSelection();
            v.Slot.Child = box;
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    void CommitEdit()
    {
        CommitNote();
        if (editing is not { Slot.Child: TextBox box } v) { editing = null; return; }
        editing = null;
        var title = box.Text.Trim();
        v.Slot.Child = v.Text;
        if (title.Length == 0 || title == v.Node.Title) return;
        var before = board.Snapshot();
        v.Node.Title = title;
        v.Text.Text = title;
        UpdateMatches();
        Remember(before);
        MarkDirty();
        UpdateDrawer();
        LinksChanged?.Invoke();
    }

    // ---------- Nota de la idea seleccionada ----------

    /// <summary>De qué idea es la nota que está en el cuadro, y cómo estaba guardada.</summary>
    string? noteNode;
    string noteShown = "";

    string NoteText => NoteBox.Text.Replace("\r\n", "\n").Trim();

    /// <summary>Pone en el cuadro la nota de la idea, sin pisar lo que se esté escribiendo en ella.</summary>
    void LoadNote(IdeaNode? n)
    {
        if (noteNode != n?.Id) CommitNote();
        else if (n == null || n.Note == noteShown) return;
        noteNode = n?.Id;
        noteShown = n?.Note ?? "";
        NoteBox.IsUndoEnabled = false; // que Ctrl+Z no traiga la nota de otra idea
        NoteBox.Text = noteShown;
        NoteBox.IsUndoEnabled = true;
    }

    /// <summary>Guarda la nota escrita, si cambió (se puede deshacer).</summary>
    void CommitNote()
    {
        if (noteNode == null || board.Node(noteNode) is not { } n) return;
        var text = NoteText;
        if (text == noteShown) return;
        var before = board.Snapshot();
        n.Note = noteShown = text;
        Remember(before);
        MarkDirty();
        if (views.TryGetValue(n.Id, out var v)) ShowBadge(v);
    }

    /// <summary>Abre la idea y deja escribir su nota.</summary>
    void WriteNote(string id)
    {
        CommitEdit();
        Select(id, null);
        Dispatcher.BeginInvoke(() =>
        {
            NoteBox.Focus();
            NoteBox.CaretIndex = NoteBox.Text.Length;
        }, DispatcherPriority.Loaded);
    }

    void NoteBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        NoteHint.Visibility = NoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        NoteCount.Text = NoteBox.Text.Length == 0 ? "" : $"{NoteBox.Text.Length}/{IdeaNode.MaxNoteLength}";
    }

    void NoteBox_LostFocus(object sender, RoutedEventArgs e) => CommitNote();

    void NoteBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) NoteBox.Text = noteShown;
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) CommitNote();
        else return;
        Surface.Focus();
        e.Handled = true;
    }

    void CancelEdit()
    {
        if (editing is not { } v) return;
        editing = null;
        v.Slot.Child = v.Text;
    }

    // ---------- Mouse ----------

    Point ToWorld(Point p) => new((p.X - pan.X) / zoom.ScaleX, (p.Y - pan.Y) / zoom.ScaleY);

    NodeView? NodeAt(Point world) =>
        views.Values.Where(v => v.Contains(world)).OrderByDescending(v => Panel.GetZIndex(v.Root)).FirstOrDefault();

    void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CommitEdit();
        Surface.Focus();
        if (e.ClickCount == 2)
        {
            AddNode(ToWorld(e.GetPosition(Surface)));
            return;
        }
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0)
        {
            // Ctrl o Mayús + arrastrar en vacío: recuadro para seleccionar varias ideas
            selectedLink = null;
            boxBase = new HashSet<string>(picked);
            if (TryFindResource("Accent") is SolidColorBrush accent) SelectBox.Fill = new SolidColorBrush(accent.Color) { Opacity = 0.12 };
            SelectBox.Width = SelectBox.Height = 0;
            drag = DragKind.Box;
            dragStart = ToWorld(e.GetPosition(Surface));
            Surface.CaptureMouse();
            return;
        }
        Select(null, null);
        StartPan(e);
    }

    void StartPan(MouseEventArgs e)
    {
        drag = DragKind.Pan;
        dragStart = e.GetPosition(Surface);
        dragOrigin = new Point(pan.X, pan.Y);
        Surface.CaptureMouse();
        Surface.Cursor = Cursors.SizeAll;
    }

    /// <summary>Botón del medio (la rueda apretada): mueve el lienzo, aunque se apriete encima de una idea.</summary>
    void Surface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || drag != DragKind.None) return;
        CommitEdit();
        Surface.Focus();
        StartPan(e);
        e.Handled = true;
    }

    void Surface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || drag != DragKind.Pan) return;
        bool moved = pan.X != dragOrigin.X || pan.Y != dragOrigin.Y;
        EndDrag();
        if (moved) SaveView();
        e.Handled = true;
    }

    void Node_MouseLeftButtonDown(NodeView v, MouseButtonEventArgs e)
    {
        if (editing == v) return; // clic dentro del texto que se está escribiendo
        e.Handled = true;
        CommitEdit();
        Surface.Focus();
        var id = v.Node.Id;
        bool adding = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        dragCollapse = false;
        if (adding && e.ClickCount == 1)
        {
            // Ctrl o Mayús + clic: agrega o quita la idea de la selección
            if (!TogglePick(id)) return;
        }
        else if (picked.Count > 1 && picked.Contains(id) && e.ClickCount == 1)
        {
            // Agarrar una idea del grupo mueve todo el grupo
            primary = id;
            selectedLink = null;
            dragCollapse = true;
            ShowSelection();
        }
        else Select(id, null);
        foreach (var g in GroupViews()) Catch(g);
        if (e.ClickCount == 2) { StartEdit(id); return; }
        BeginMove(v, ToWorld(e.GetPosition(Surface)));
        Surface.CaptureMouse();
    }

    /// <summary>Agrega la idea a la selección o la quita. Devuelve si quedó seleccionada.</summary>
    bool TogglePick(string id)
    {
        selectedLink = null;
        if (picked.Remove(id))
        {
            if (primary == id) primary = picked.FirstOrDefault();
            ShowSelection();
            return false;
        }
        picked.Add(id);
        primary = id;
        ShowSelection();
        return true;
    }

    /// <summary>Empieza a mover la idea (y las demás seleccionadas con ella).</summary>
    void BeginMove(NodeView v, Point world)
    {
        moveSamples.Clear();
        drag = DragKind.Move;
        dragNode = v.Node.Id;
        dragStart = world;
        dragOrigin = new Point(v.Node.X, v.Node.Y);
        dragGroup.Clear();
        foreach (var g in GroupViews()) dragGroup[g.Node.Id] = new Point(g.Node.X, g.Node.Y);
        dragGroup[v.Node.Id] = dragOrigin;
        dragBefore = board.Snapshot();
        dragMoved = false;
    }

    void MoveTo(Point w)
    {
        SampleMove(w);
        double dx = w.X - dragStart.X, dy = w.Y - dragStart.Y;
        if (!dragMoved && Math.Abs(dx) + Math.Abs(dy) < 3 / zoom.ScaleX) return;
        dragMoved = true;
        foreach (var (id, origin) in dragGroup)
        {
            if (!views.TryGetValue(id, out var v)) continue;
            v.Node.X = Math.Round(origin.X + dx);
            v.Node.Y = Math.Round(origin.Y + dy);
            Canvas.SetLeft(v.Root, v.Node.X);
            Canvas.SetTop(v.Root, v.Node.Y);
        }
        UpdateLines();
    }

    /// <summary>Selecciona las ideas que toca el recuadro (sumadas a las que ya estaban).</summary>
    void BoxSelect(Rect rect)
    {
        picked.Clear();
        picked.UnionWith(boxBase);
        foreach (var nv in views.Values)
            if (rect.IntersectsWith(new Rect(nv.Node.X, nv.Node.Y, nv.Width, nv.Height))) picked.Add(nv.Node.Id);
        if (primary == null || !picked.Contains(primary)) primary = picked.FirstOrDefault();
        foreach (var nv in views.Values) nv.Halo.Visibility = picked.Contains(nv.Node.Id) ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Las ideas seleccionadas que están en el lienzo.</summary>
    IEnumerable<NodeView> GroupViews() => picked.Select(id => views.GetValueOrDefault(id)).OfType<NodeView>().ToList();

    /// <summary>Atrapar una idea mientras se desliza: se queda donde está.</summary>
    void Catch(NodeView v)
    {
        if (!v.Gliding) return;
        v.VelX = v.VelY = 0;
        v.Node.X = Math.Round(v.Node.X);
        v.Node.Y = Math.Round(v.Node.Y);
        Canvas.SetLeft(v.Root, v.Node.X);
        Canvas.SetTop(v.Root, v.Node.Y);
        MarkDirty();
    }

    void Dot_MouseLeftButtonDown(NodeView v, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CommitEdit();
        Surface.Focus();
        Select(v.Node.Id, null);
        drag = DragKind.Connect;
        dragNode = v.Node.Id;
        var c = v.Center;
        TempLine.X1 = TempLine.X2 = c.X;
        TempLine.Y1 = TempLine.Y2 = c.Y;
        TempLine.Visibility = Visibility.Visible;
        Surface.CaptureMouse();
    }

    void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        switch (drag)
        {
            case DragKind.Pan:
                var p = e.GetPosition(Surface);
                pan.X = dragOrigin.X + p.X - dragStart.X;
                pan.Y = dragOrigin.Y + p.Y - dragStart.Y;
                break;
            case DragKind.Move when dragNode != null:
                MoveTo(ToWorld(e.GetPosition(Surface)));
                break;
            case DragKind.Box:
                var b = ToWorld(e.GetPosition(Surface));
                var rect = new Rect(dragStart, b);
                Canvas.SetLeft(SelectBox, rect.X);
                Canvas.SetTop(SelectBox, rect.Y);
                SelectBox.Width = rect.Width;
                SelectBox.Height = rect.Height;
                SelectBox.StrokeThickness = 1.5 / zoom.ScaleX;
                SelectBox.Visibility = Visibility.Visible;
                BoxSelect(rect);
                break;
            case DragKind.Connect:
                var at = ToWorld(e.GetPosition(Surface));
                var target = NodeAt(at);
                if (target?.Node.Id == dragNode) target = null;
                if (target != connectTarget)
                {
                    if (connectTarget != null && !picked.Contains(connectTarget.Node.Id)) connectTarget.Halo.Visibility = Visibility.Hidden;
                    connectTarget = target;
                    if (target != null) target.Halo.Visibility = Visibility.Visible;
                }
                var end = target?.Center ?? at;
                TempLine.X2 = end.X;
                TempLine.Y2 = end.Y;
                break;
        }
    }

    void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var kind = drag;
        var at = ToWorld(e.GetPosition(Surface));
        EndDrag();
        switch (kind)
        {
            case DragKind.Pan when pan.X != dragOrigin.X || pan.Y != dragOrigin.Y:
                SaveView();
                break;
            case DragKind.Move when dragMoved && dragBefore != null:
                Remember(dragBefore);
                MarkDirty();
                Launch(dragGroup.Keys.Select(id => views.GetValueOrDefault(id)).OfType<NodeView>().ToList());
                break;
            case DragKind.Move when dragCollapse && dragNode != null:
                Select(dragNode, null); // clic sin mover sobre una idea del grupo: queda solo ella
                break;
            case DragKind.Box:
                ShowSelection();
                break;
            case DragKind.Connect when dragNode != null:
                var target = NodeAt(at);
                if (target != null) Connect(dragNode, target.Node.Id);
                else if (views.TryGetValue(dragNode, out var from) && (at - from.Center).Length > 60) AddNode(at, dragNode); // soltar en vacío: idea nueva ya conectada
                break;
        }
    }

    void Surface_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (drag == DragKind.Move && dragMoved && dragBefore != null) { Remember(dragBefore); MarkDirty(); }
        if (drag == DragKind.Pan) SaveView();
        EndDrag();
    }

    void EndDrag()
    {
        var was = drag;
        drag = DragKind.None;
        if (was != DragKind.None && Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
        Surface.Cursor = null;
        TempLine.Visibility = Visibility.Collapsed;
        SelectBox.Visibility = Visibility.Collapsed;
        connectTarget = null;
        ShowSelection();
    }

    void Surface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(Surface), e.Delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;
    }

    void ZoomAt(Point screen, double factor)
    {
        var world = ToWorld(screen);
        double s = Math.Clamp(zoom.ScaleX * factor, MinZoom, MaxZoom);
        zoom.ScaleX = zoom.ScaleY = s;
        pan.X = screen.X - world.X * s;
        pan.Y = screen.Y - world.Y * s;
        SaveView();
    }

    void Surface_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        rightClickAt = ToWorld(e.GetPosition(Surface));
        Surface.Focus();
    }

    // ---------- Vista ----------

    /// <summary>Fondo de puntitos como el de las burbujas, pegado al lienzo: se desplaza y escala con él.</summary>
    void PaintDots()
    {
        var dots = TagBubbles.MakeDotGrid(TagBubbles.DotColor(this));
        dots.Transform = World.RenderTransform;
        Surface.Background = dots;
    }

    /// <summary>La primera vez que se ve el panel: la última vista guardada, o todas las ideas a la vista.</summary>
    void EnsureView()
    {
        if (viewReady || Surface.ActualWidth <= 0) return;
        viewReady = true;
        if (board.Zoom > 0)
        {
            zoom.ScaleX = zoom.ScaleY = Math.Clamp(board.Zoom, MinZoom, MaxZoom);
            pan.X = board.PanX;
            pan.Y = board.PanY;
            ShowZoom();
        }
        else FitView(save: false);
    }

    void FitView(bool save = true)
    {
        UpdateLayout();
        double w = Surface.ActualWidth, h = Surface.ActualHeight;
        if (w <= 0 || h <= 0) return;
        if (views.Count == 0)
        {
            zoom.ScaleX = zoom.ScaleY = 1;
            pan.X = w / 2;
            pan.Y = h / 2;
        }
        else
        {
            double left = views.Values.Min(v => v.Node.X), top = views.Values.Min(v => v.Node.Y);
            double right = views.Values.Max(v => v.Node.X + v.Width), bottom = views.Values.Max(v => v.Node.Y + v.Height);
            double s = Math.Clamp(Math.Min((w - 80) / Math.Max(right - left, 1), (h - 80) / Math.Max(bottom - top, 1)), MinZoom, 1);
            zoom.ScaleX = zoom.ScaleY = s;
            pan.X = w / 2 - (left + right) / 2 * s;
            pan.Y = h / 2 - (top + bottom) / 2 * s;
        }
        if (save) SaveView(); else ShowZoom();
    }

    void SaveView()
    {
        ShowZoom();
        board.Zoom = Math.Round(zoom.ScaleX, 4);
        board.PanX = Math.Round(pan.X, 1);
        board.PanY = Math.Round(pan.Y, 1);
        MarkDirty();
    }

    void ShowZoom() => ZoomText.Text = $"{zoom.ScaleX * 100:0}%";

    /// <summary>Ancho del lienzo que no tapa la lista de archivos de la idea (que sale a la derecha).</summary>
    double FreeWidth => Surface.ActualWidth > 700 ? Surface.ActualWidth - Drawer.Width - 24 : Surface.ActualWidth;

    /// <summary>Un lugar libre cerca del centro de lo visible, para una idea nueva (sin taparse con otra).</summary>
    Point VisibleCenter
    {
        get
        {
            var p = ToWorld(new Point(FreeWidth / 2, Surface.ActualHeight / 2));
            for (int i = 0; i < 12 && views.Values.Any(v => Math.Abs(v.Center.X - p.X) < 170 && Math.Abs(v.Center.Y - p.Y) < 60); i++)
                p.Y += 70;
            return p;
        }
    }

    // ---------- Archivos de las ideas (lo que usa la ventana principal) ----------

    /// <summary>Todas las ideas de todas las pestañas, por nombre.</summary>
    public List<IdeaNode> Ideas() =>
        book.Boards.SelectMany(b => b.Nodes).OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Las ideas de cada pestaña (en el orden de las pestañas), cada grupo por nombre.</summary>
    public List<(string TabId, string Tab, List<IdeaNode> Ideas)> IdeasByTab() =>
        book.Boards.Select(b => (b.Id.ToString(), b.Name, b.Nodes.OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToList())).ToList();

    public int TabCount => book.Boards.Count;

    /// <summary>El nombre de la pestaña donde está la idea.</summary>
    public string TabOf(string nodeId) => book.BoardOf(nodeId)?.Name ?? "";

    /// <summary>Las ideas (de todas las pestañas) que tienen enlazado ese archivo, por nombre.</summary>
    public List<IdeaNode> IdeasWithFile(string fileId) =>
        book.Boards.SelectMany(b => b.Nodes).Where(n => n.Files.Contains(fileId)).OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Si la idea está en otra pestaña, abre esa pestaña.</summary>
    void ShowTabOf(string nodeId)
    {
        if (board.Node(nodeId) == null && book.BoardOf(nodeId) is { } b) SwitchTo(b);
    }

    /// <summary>Enlaza archivos a una idea (se puede deshacer). Devuelve cuántos eran nuevos en ella.</summary>
    public int AddFiles(string nodeId, IEnumerable<string> fileIds)
    {
        CommitEdit();
        ShowTabOf(nodeId);
        var n = board.Node(nodeId);
        if (n == null) return 0;
        var add = fileIds.Distinct().Where(id => !n.Files.Contains(id)).ToList();
        if (add.Count == 0)
        {
            ShowToast(L.T($"Already linked to “{n.Title}”.", $"Ya estaba enlazado a «{n.Title}»."));
            return 0;
        }
        var before = board.Snapshot();
        n.Files.AddRange(add);
        Remember(before);
        Rebuild();
        MarkDirty();
        ShowToast(add.Count == 1 ? L.T($"1 file linked to “{n.Title}”.", $"1 archivo enlazado a «{n.Title}».")
                                 : L.T($"{add.Count} files linked to “{n.Title}”.", $"{add.Count} archivos enlazados a «{n.Title}»."), canUndo: true);
        return add.Count;
    }

    /// <summary>Quita archivos de una idea (se puede deshacer). Los archivos no se tocan.</summary>
    public void RemoveFiles(string nodeId, IEnumerable<string> fileIds)
    {
        ShowTabOf(nodeId);
        var n = board.Node(nodeId);
        if (n == null) return;
        var gone = fileIds.Where(n.Files.Contains).Distinct().ToList();
        if (gone.Count == 0) return;
        CommitEdit();
        var before = board.Snapshot();
        n.Files.RemoveAll(gone.Contains);
        Remember(before);
        Rebuild();
        MarkDirty();
        ShowToast(gone.Count == 1 ? L.T($"1 file removed from “{n.Title}” (the file itself is untouched).", $"1 archivo quitado de «{n.Title}» (el archivo no se toca).")
                                  : L.T($"{gone.Count} files removed from “{n.Title}” (the files themselves are untouched).", $"{gone.Count} archivos quitados de «{n.Title}» (los archivos no se tocan)."), canUndo: true);
    }

    /// <summary>Crea una idea nueva con esos archivos en el centro de la vista y deja escribir su nombre.
    /// Se llama justo después de mostrar el panel: espera a que el lienzo tenga tamaño.</summary>
    public void NewIdeaWithFiles(List<string> fileIds, string? tabId = null) => Dispatcher.BeginInvoke(() =>
    {
        CommitEdit();
        // En la pestaña elegida (si sigue existiendo); si no, en la que está abierta
        if (tabId != null && book.Boards.FirstOrDefault(b => b.Id.ToString() == tabId) is { } tab) SwitchTo(tab);
        UpdateLayout();
        EnsureView();
        AddNode(VisibleCenter, null, fileIds);
    }, DispatcherPriority.Loaded);

    /// <summary>Selecciona una idea y mueve la vista hasta ella (sin cambiar el zoom).</summary>
    public void FocusIdea(string nodeId) => Dispatcher.BeginInvoke(() =>
    {
        CommitEdit();
        ShowTabOf(nodeId);
        UpdateLayout();
        EnsureView();
        if (!views.TryGetValue(nodeId, out var v)) return;
        // El centro de lo que queda libre a la izquierda de la lista de archivos de la idea
        double free = FreeWidth;
        pan.X = free / 2 - (v.Node.X + v.Width / 2) * zoom.ScaleX;
        pan.Y = Surface.ActualHeight / 2 - (v.Node.Y + v.Height / 2) * zoom.ScaleY;
        SaveView();
        Select(nodeId, null);
        Surface.Focus();
    }, DispatcherPriority.Loaded);

    /// <summary>Dónde está un archivo, para mostrarlo debajo de su nombre: «2026 › Viajes › Playa».</summary>
    public static string WhereText(FileEntry f)
    {
        var dir = System.IO.Path.GetDirectoryName(f.FileName) ?? "";
        var where = dir.Length == 0 ? f.Year : $"{f.Year} › {dir.Replace("\\", " › ")}";
        return f.Archived ? where + L.T(" · archived", " · archivado") : where;
    }

    // ---------- Lista de archivos de la idea seleccionada ----------

    public sealed record FileItem(string Id, string Name, string Where, string Glyph, Brush Brush, double Fade, string Tip, bool Exists);

    string? drawerKey;

    void UpdateDrawer()
    {
        var n = selectedNode != null ? board.Node(selectedNode) : null;
        LoadNote(svc == null ? null : n);
        if (n == null || svc == null)
        {
            drawerKey = null;
            Drawer.Visibility = Visibility.Collapsed;
            DrawerList.ItemsSource = null;
            return;
        }
        // Solo se rehace si cambió algo de la idea (para no perder lo marcado en la lista)
        var key = $"{n.Id}|{n.Title}|{n.Color}|{string.Join(",", n.Files)}";
        Drawer.Visibility = Visibility.Visible;
        if (key == drawerKey) return;
        drawerKey = key;
        DrawerDot.Fill = ColorUtil.ToBrush(n.Color);
        DrawerTitle.Text = n.Title;
        var files = new Dictionary<string, FileEntry>();
        foreach (var f in svc.Data.Files) files.TryAdd(f.Id, f);
        var missing = new Dictionary<string, FileEntry>();
        foreach (var f in svc.Data.MissingFiles) missing.TryAdd(f.Id, f);
        var items = n.Files.Select(id =>
        {
            if (files.TryGetValue(id, out var f))
            {
                var path = svc.FullPath(f);
                return new FileItem(id, System.IO.Path.GetFileName(f.FileName), WhereText(f), FileRow.IconFor(path), FileRow.IconBrushFor(path), 1, path, true);
            }
            var name = missing.TryGetValue(id, out var m) ? System.IO.Path.GetFileName(m.FileName) : L.T("Unknown file", "Archivo desconocido");
            var muted = TryFindResource("Muted") as Brush ?? Brushes.Gray;
            return new FileItem(id, name, L.T("Not found in the library (deleted or moved out)", "No está en la biblioteca (se borró o se sacó)"),
                "", muted, 0.6, L.T("You can remove it from the idea.", "Puedes quitarlo de la idea."), false);
        }).ToList();
        DrawerList.ItemsSource = items;
        int ok = items.Count(i => i.Exists);
        DrawerCount.Text = items.Count == 0 ? L.T("No files", "Sin archivos")
            : (items.Count == 1 ? L.T("1 file", "1 archivo") : L.T($"{items.Count} files", $"{items.Count} archivos"))
              + (ok < items.Count ? L.T($" · {items.Count - ok} not found", items.Count - ok == 1 ? " · 1 no encontrado" : $" · {items.Count - ok} no encontrados") : "");
        DrawerEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    List<FileItem> DrawerSelection() => DrawerList.SelectedItems.Cast<FileItem>().ToList();

    void OpenFromDrawer(FileItem item)
    {
        if (!item.Exists) return;
        var all = ((IEnumerable<FileItem>)DrawerList.ItemsSource).Where(i => i.Exists).Select(i => i.Id).ToList();
        OpenFileRequested?.Invoke(item.Id, all);
    }

    void DrawerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DrawerList.SelectedItems.Count == 1 && DrawerList.SelectedItem is FileItem { Exists: true } i) FileSelected?.Invoke(i.Id);
    }

    void DrawerList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(DrawerList, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: FileItem i })
            OpenFromDrawer(i);
    }

    void DrawerList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DrawerList.SelectedItem is FileItem i) { OpenFromDrawer(i); e.Handled = true; }
        else if (e.Key == Key.Delete && selectedNode != null && DrawerSelection() is { Count: > 0 } sel)
        {
            RemoveFiles(selectedNode, sel.Select(x => x.Id));
            DrawerList.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape) { Surface.Focus(); e.Handled = true; }
    }

    void DrawerList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var sel = DrawerSelection();
        if (sel.Count == 0) { e.Handled = true; return; }
        DrawerOpenItem.IsEnabled = DrawerShowItem.IsEnabled = sel.Count == 1 && sel[0].Exists;
    }

    void DrawerOpen_Click(object sender, RoutedEventArgs e)
    {
        if (DrawerList.SelectedItem is FileItem i) OpenFromDrawer(i);
    }

    void DrawerShow_Click(object sender, RoutedEventArgs e)
    {
        if (DrawerList.SelectedItem is FileItem { Exists: true } i) ShowFileRequested?.Invoke(i.Id);
    }

    void DrawerRemove_Click(object sender, RoutedEventArgs e)
    {
        if (selectedNode != null) RemoveFiles(selectedNode, DrawerSelection().Select(x => x.Id));
    }

    void DrawerClose_Click(object sender, RoutedEventArgs e)
    {
        Select(null, null);
        Surface.Focus();
    }

    void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        CommitEdit();
        if (svc == null || selectedNode == null || board.Node(selectedNode) is not { } n) return;
        var dlg = new IdeaFilesWindow(svc, n) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true) AddFiles(n.Id, dlg.Chosen);
    }

    // ---------- Soltar archivos arrastrados desde la lista ----------

    NodeView? dropTarget;

    static List<string> DraggedIds(DragEventArgs e) =>
        e.Data.GetData(FileIdsFormat) is string s ? s.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList() : new();

    void SetDropTarget(NodeView? v)
    {
        if (dropTarget == v) return;
        dropTarget = v;
        ShowSelection();
    }

    static string FilesText(int n) => n == 1 ? L.T("1 file", "1 archivo") : L.T($"{n} files", $"{n} archivos");

    void Surface_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(FileIdsFormat)) return;
        e.Handled = true;
        var ids = DraggedIds(e);
        if (ids.Count == 0)
        {
            e.Effects = DragDropEffects.None;
            SetDropTarget(null);
            ShowToast(L.T("Only files can be linked to ideas (not folders).", "Solo los archivos se pueden enlazar a las ideas (las carpetas no)."));
            return;
        }
        var target = NodeAt(ToWorld(e.GetPosition(Surface)));
        SetDropTarget(target);
        e.Effects = DragDropEffects.Copy;
        ShowToast(target != null
            ? L.T($"Drop to link {FilesText(ids.Count)} to “{target.Node.Title}”.", $"Suelta para enlazar {FilesText(ids.Count)} a «{target.Node.Title}».")
            : L.T($"Drop on an idea, or here to create a new idea with {FilesText(ids.Count)}.", $"Suelta sobre una idea, o aquí para crear una idea nueva con {FilesText(ids.Count)}."));
    }

    void Surface_DragLeave(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(Surface);
        if (p.X > 0 && p.Y > 0 && p.X < Surface.ActualWidth && p.Y < Surface.ActualHeight) return; // pasó sobre algo de adentro
        SetDropTarget(null);
        HideToast();
    }

    void Surface_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(FileIdsFormat)) return;
        e.Handled = true;
        var ids = DraggedIds(e);
        var at = ToWorld(e.GetPosition(Surface));
        var target = NodeAt(at);
        SetDropTarget(null);
        HideToast();
        if (ids.Count == 0) return;
        // Cuando termine el arrastre (durante el arrastre no se puede escribir el nombre de una idea nueva)
        Dispatcher.BeginInvoke(() =>
        {
            Surface.Focus();
            if (target != null) { AddFiles(target.Node.Id, ids); Select(target.Node.Id, null); }
            else AddNode(at, null, ids);
        });
    }

    // ---------- Teclado y botones ----------

    void Surface_KeyDown(object sender, KeyEventArgs e)
    {
        if (editing != null) return;
        var mods = Keyboard.Modifiers;
        bool ctrl = mods == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.F when ctrl: SearchBox.Focus(); SearchBox.SelectAll(); break;
            case Key.T when ctrl: NewTab(); break;
            case Key.W when ctrl: CloseTab(board); break;
            case Key.Tab when ctrl: NextTab(1); break;
            case Key.Tab when mods == (ModifierKeys.Control | ModifierKeys.Shift): NextTab(-1); break;
            case Key.Z when ctrl: Undo(); break;
            case Key.Y when ctrl: Redo(); break;
            case Key.Z when mods == (ModifierKeys.Control | ModifierKeys.Shift): Redo(); break;
            case Key.Delete when selectedNode != null: DeleteNodes(picked.ToList()); break;
            case Key.A when ctrl:
                // Seleccionar todas las ideas de la pestaña
                selectedLink = null;
                picked.UnionWith(views.Keys);
                primary ??= picked.FirstOrDefault();
                ShowSelection();
                break;
            case Key.Delete when selectedLink != null: DeleteLink(selectedLink); break;
            case Key.F2 or Key.Enter when selectedNode != null: StartEdit(selectedNode); break;
            case Key.Escape: Select(null, null); break;
            // Flechas: mover la vista del lienzo
            case Key.Up or Key.Down or Key.Left or Key.Right when mods == ModifierKeys.None:
                pan.X += e.Key == Key.Left ? 60 : e.Key == Key.Right ? -60 : 0;
                pan.Y += e.Key == Key.Up ? 60 : e.Key == Key.Down ? -60 : 0;
                SaveView();
                break;
            default: return;
        }
        e.Handled = true;
    }

    void NewIdea_Click(object sender, RoutedEventArgs e) => AddNode(VisibleCenter);
    void NewIdeaHere_Click(object sender, RoutedEventArgs e) => AddNode(rightClickAt);
    void Fit_Click(object sender, RoutedEventArgs e) => FitView();

    // ---------- Buscar ideas ----------

    List<string> matches = new();
    int matchIndex;

    /// <summary>¿El nombre de la idea contiene lo buscado? (sin importar mayúsculas ni acentos)</summary>
    static bool Matches(string title, string query) =>
        System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(title, query,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        // Búsqueda nueva: empieza por la primera que coincide
        matches = new();
        matchIndex = 0;
        UpdateMatches();
        if (matches.Count > 0) GoToMatch();
    }

    /// <summary>Vuelve a buscar (al escribir, o si las ideas cambiaron mientras se busca) sin mover la vista.</summary>
    void UpdateMatches()
    {
        var q = SearchBox.Text.Trim();
        var current = matchIndex < matches.Count ? matches[matchIndex] : null;
        // De arriba abajo y de izquierda a derecha, como se leen en el lienzo
        matches = q.Length == 0 ? new() : board.Nodes.Where(n => Matches(n.Title, q) || MatchingFiles(n, q).Any())
            .OrderBy(n => n.Y).ThenBy(n => n.X).Select(n => n.Id).ToList();
        matchIndex = current != null && matches.IndexOf(current) is >= 0 and var i ? i : Math.Min(matchIndex, Math.Max(0, matches.Count - 1));
        ShowMatches();
    }

    /// <summary>Los archivos enlazados a la idea cuyo nombre contiene lo buscado.</summary>
    IEnumerable<string> MatchingFiles(IdeaNode n, string query) =>
        n.Files.Where(id => FileOf(id) is { } f && Matches(System.IO.Path.GetFileName(f.FileName), query));

    void Search_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when matches.Count > 0:
                matchIndex = (matchIndex + (Keyboard.Modifiers == ModifierKeys.Shift ? matches.Count - 1 : 1)) % matches.Count;
                ShowMatches();
                GoToMatch();
                break;
            case Key.Escape:
                SearchBox.Clear();
                Surface.Focus();
                break;
            case Key.Down when matches.Count > 0:
                // Bajar al lienzo con la idea encontrada elegida (para escribir, borrar, etc.)
                Surface.Focus();
                break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>Las ideas que coinciden se ven normales y las demás se apagan; el contador dice cuál es la actual.</summary>
    void ShowMatches()
    {
        bool searching = SearchBox.Text.Trim().Length > 0;
        foreach (var v in views.Values)
            v.Root.Opacity = !searching || matches.Contains(v.Node.Id) ? 1 : 0.25;
        SearchCount.Text = !searching ? "" : matches.Count == 0 ? L.T("none", "ninguna") : $"{matchIndex + 1} / {matches.Count}";
    }

    /// <summary>Elige la idea encontrada y mueve la vista hasta ella (sin quitarle el teclado al cuadro de búsqueda).</summary>
    void GoToMatch()
    {
        if (matchIndex >= matches.Count || !views.TryGetValue(matches[matchIndex], out var v)) return;
        UpdateLayout();
        pan.X = FreeWidth / 2 - (v.Node.X + v.Width / 2) * zoom.ScaleX;
        pan.Y = Surface.ActualHeight / 2 - (v.Node.Y + v.Height / 2) * zoom.ScaleY;
        SaveView();
        Select(v.Node.Id, null);
        // Si se encontró por un archivo, se marca ese archivo en la lista de la idea
        var q = SearchBox.Text.Trim();
        var found = Matches(v.Node.Title, q) ? new HashSet<string>() : MatchingFiles(v.Node, q).ToHashSet();
        DrawerList.SelectedItems.Clear();
        if (DrawerList.ItemsSource is IEnumerable<FileItem> items)
            foreach (var i in items.Where(i => found.Contains(i.Id))) DrawerList.SelectedItems.Add(i);
        if (DrawerList.SelectedItems.Count > 0) DrawerList.ScrollIntoView(DrawerList.SelectedItems[0]);
    }
    void Back_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    // ---------- Pestañas ----------

    /// <summary>La última pestaña cerrada (y dónde estaba), mientras se puede deshacer desde el aviso.</summary>
    (IdeaBoard Board, int Index)? closedTab;
    /// <summary>La pestaña a la que se le está cambiando el nombre.</summary>
    IdeaBoard? renamingTab;

    /// <summary>Abre otra pestaña: guarda lo escrito y muestra sus ideas con su propia vista.</summary>
    void SwitchTo(IdeaBoard b)
    {
        if (b == board || !book.Boards.Contains(b)) return;
        CommitEdit();
        StopGliding();
        board = b;
        book.Active = b.Id;
        selectedNode = null;
        selectedLink = null;
        viewReady = false;
        Rebuild();
        EnsureView();
        ShowTabs();
        MarkDirty(); // se recuerda qué pestaña quedó abierta
    }

    void NextTab(int dir)
    {
        int i = book.Boards.IndexOf(board);
        SwitchTo(book.Boards[(i + dir + book.Boards.Count) % book.Boards.Count]);
    }

    void NewTab()
    {
        CommitEdit();
        int n = book.Boards.Count + 1;
        while (book.Boards.Any(b => b.Name == L.T($"Ideas {n}", $"Ideas {n}"))) n++;
        var b = new IdeaBoard { Name = $"Ideas {n}" };
        EnsureOneIdea(b);
        book.Boards.Insert(book.Boards.IndexOf(board) + 1, b);
        SwitchTo(b);
        StartRenameTab(b);
    }

    /// <summary>Cierra una pestaña (no la última). Si tiene algo más que la idea inicial, pregunta antes; se puede deshacer.</summary>
    void CloseTab(IdeaBoard b)
    {
        if (book.Boards.Count <= 1)
        {
            ShowToast(L.T("There is always at least one tab.", "Siempre queda al menos una pestaña."));
            return;
        }
        CommitEdit();
        bool hasWork = b.Nodes.Count > 1 || b.Nodes.Any(n => n.Files.Count > 0 || n.Note.Length > 0 || n.Title != L.T("Main idea", "Idea principal"));
        if (hasWork)
        {
            var ideas = b.Nodes.Count == 1 ? L.T("1 idea", "1 idea") : L.T($"{b.Nodes.Count} ideas", $"{b.Nodes.Count} ideas");
            var answer = AppDialog.Show(Window.GetWindow(this),
                L.T($"Close the tab “{b.Name}”? Its {ideas} will be deleted (the linked files are not touched).",
                    $"¿Cerrar la pestaña «{b.Name}»? Se borrarán sus ideas ({ideas}); los archivos enlazados no se tocan."),
                L.T("Close tab", "Cerrar pestaña"), MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }
        int i = book.Boards.IndexOf(b);
        if (b == board) SwitchTo(book.Boards[i == book.Boards.Count - 1 ? i - 1 : i + 1]);
        book.Boards.Remove(b);
        history.Remove(b.Id);
        ShowTabs();
        MarkDirty();
        LinksChanged?.Invoke();
        ShowToast(L.T($"Tab “{b.Name}” closed.", $"Pestaña «{b.Name}» cerrada."), canUndo: true);
        closedTab = (b, i);
    }

    void ReopenTab((IdeaBoard Board, int Index) ct)
    {
        closedTab = null;
        HideToast();
        if (book.Boards.Contains(ct.Board)) return;
        book.Boards.Insert(Math.Min(ct.Index, book.Boards.Count), ct.Board);
        SwitchTo(ct.Board);
        LinksChanged?.Invoke();
        Surface.Focus();
    }

    void RenameTab(IdeaBoard b, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == b.Name) return;
        b.Name = name.Length > IdeaBook.MaxNameLength ? name[..IdeaBook.MaxNameLength] : name;
        MarkDirty();
        LinksChanged?.Invoke();
    }

    void StartRenameTab(IdeaBoard b)
    {
        renamingTab = b;
        ShowTabs();
    }

    /// <summary>Dibuja la barra de pestañas: la abierta se une al lienzo, como en un navegador.</summary>
    void ShowTabs()
    {
        TabsBar.Children.Clear();
        foreach (var b in book.Boards) TabsBar.Children.Add(MakeTab(b));
        var add = new Button
        {
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(9, 5, 9, 5),
            Margin = new Thickness(4, 0, 0, 4),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = L.T("New tab (Ctrl+T)", "Nueva pestaña (Ctrl+T)"),
            Content = new TextBlock { Text = "\uE710", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12 },
        };
        add.Click += (_, _) => NewTab();
        TabsBar.Children.Add(add);
    }

    FrameworkElement MakeTab(IdeaBoard b)
    {
        bool on = b == board;
        var tab = new Border
        {
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            BorderThickness = on ? new Thickness(1, 1, 1, 0) : new Thickness(0),
            Padding = on ? new Thickness(13, 7, 5, 8) : new Thickness(14, 8, 6, 8),
            Margin = new Thickness(0, 0, 2, 0),
            MinWidth = 110,
            Cursor = Cursors.Hand,
            ToolTip = on ? L.T("Double-click to rename", "Doble clic para cambiar el nombre") : b.Name,
        };
        tab.SetResourceReference(Border.BorderBrushProperty, "Line");
        if (on) tab.SetResourceReference(Border.BackgroundProperty, "SidebarBg");
        else
        {
            tab.Background = Brushes.Transparent;
            tab.MouseEnter += (_, _) => tab.SetResourceReference(Border.BackgroundProperty, "Hover");
            tab.MouseLeave += (_, _) => tab.Background = Brushes.Transparent;
        }

        var close = new Button
        {
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(5),
            Margin = new Thickness(8, -2, 0, -2),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = L.T("Close tab (Ctrl+W)", "Cerrar pestaña (Ctrl+W)"),
            Content = new TextBlock { Text = "\uE711", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 9 },
            Visibility = book.Boards.Count > 1 && on ? Visibility.Visible : Visibility.Hidden,
        };
        close.Click += (_, _) => CloseTab(b);
        if (book.Boards.Count > 1 && !on)
        {
            tab.MouseEnter += (_, _) => close.Visibility = Visibility.Visible;
            tab.MouseLeave += (_, _) => close.Visibility = Visibility.Hidden;
        }

        var row = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        row.Children.Add(close);
        if (b == renamingTab)
        {
            var box = new TextBox
            {
                Text = b.Name,
                MinWidth = 90,
                MaxWidth = 200,
                MaxLength = IdeaBook.MaxNameLength,
                Padding = new Thickness(4, 1, 4, 1),
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
            };
            bool done = false;
            void Finish(bool keep)
            {
                if (done) return;
                done = true;
                renamingTab = null;
                if (keep) RenameTab(b, box.Text);
                ShowTabs();
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Finish(true); Surface.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { Finish(false); Surface.Focus(); e.Handled = true; }
            };
            box.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() => Finish(true));
            row.Children.Add(box);
            Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Loaded);
        }
        else
        {
            var text = new TextBlock
            {
                Text = b.Name,
                MaxWidth = 200,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal,
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, on ? "Text" : "Muted");
            row.Children.Add(text);
        }
        tab.Child = row;

        tab.MouseLeftButtonDown += (_, e) =>
        {
            if (b == renamingTab) return;
            if (e.ClickCount == 2 && on) { StartRenameTab(b); e.Handled = true; return; }
            if (!on) { SwitchTo(b); Surface.Focus(); e.Handled = true; }
        };
        // Clic con la rueda: cerrar, como en un navegador
        tab.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { CloseTab(b); e.Handled = true; } };

        var menu = new ContextMenu();
        var rename = new MenuItem { Header = L.T("Rename tab", "Cambiar nombre"), Icon = Glyph("\uE8AC") };
        rename.Click += (_, _) => { SwitchTo(b); StartRenameTab(b); };
        var add = new MenuItem { Header = L.T("New tab", "Nueva pestaña"), InputGestureText = "Ctrl+T", Icon = Glyph("\uE710") };
        add.Click += (_, _) => { SwitchTo(b); NewTab(); };
        var del = new MenuItem { Header = L.T("Close tab", "Cerrar pestaña"), InputGestureText = "Ctrl+W", Icon = Glyph("\uE711"), IsEnabled = book.Boards.Count > 1 };
        del.SetResourceReference(ForegroundProperty, "Danger");
        del.Click += (_, _) => CloseTab(b);
        menu.Items.Add(rename);
        menu.Items.Add(add);
        menu.Items.Add(new Separator());
        menu.Items.Add(del);
        tab.ContextMenu = menu;
        return tab;
    }

    /// <summary>La rueda sobre las pestañas las desplaza de lado (si no caben).</summary>
    void Tabs_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = (ScrollViewer)sender;
        sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    void ShowToast(string text, bool canUndo = false)
    {
        closedTab = null;
        ToastText.Text = text;
        ToastUndo.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
        Toast.Visibility = Visibility.Visible;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void HideToast()
    {
        closedTab = null;
        toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    void ToastUndo_Click(object sender, RoutedEventArgs e)
    {
        if (closedTab is { } ct) { ReopenTab(ct); return; }
        Undo();
        Surface.Focus();
    }
}
