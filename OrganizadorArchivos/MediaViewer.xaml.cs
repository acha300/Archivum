using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OrganizadorArchivos;

public enum MediaKind { Other, Image, Video, Audio, Blend, Paint, Pdf, Document, Model3D }

/// <summary>Muestra una foto o reproduce un video. Se usa en la vista previa y en el visor grande.</summary>
public partial class MediaViewer : UserControl
{
    static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp", ".heic" };

    static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".3gp", ".mpg", ".mpeg", ".mts" };

    static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".mid", ".midi", ".aiff", ".aif" };

    public static MediaKind GetKind(string path)
    {
        var ext = Path.GetExtension(path);
        if (ImageExtensions.Contains(ext)) return MediaKind.Image;
        if (VideoExtensions.Contains(ext)) return MediaKind.Video;
        if (AudioExtensions.Contains(ext)) return MediaKind.Audio;
        if (BlendFile.IsBlend(path)) return MediaKind.Blend;
        if (PaintFile.IsPaint(path)) return MediaKind.Paint;
        if (DocFile.IsPdf(path)) return MediaKind.Pdf;
        if (DocFile.IsModel3D(path)) return MediaKind.Model3D;
        if (DocFile.IsOffice(path)) return MediaKind.Document;
        return MediaKind.Other;
    }

    /// <summary>Proyecto de Adobe Substance 3D Painter (.spp): se reconoce, pero no trae miniatura útil.</summary>
    public static bool IsSubstance(string path) =>
        Path.GetExtension(path).Equals(".spp", StringComparison.OrdinalIgnoreCase);

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    bool isPlaying;
    bool isSeeking;
    IDisposable? diskHold;
    string? currentPath;

    /// <summary>Archivo que se está mostrando ahora (null si ninguno).</summary>
    public string? CurrentPath => currentPath;

    public MediaViewer()
    {
        InitializeComponent();
        timer.Tick += (_, _) => UpdateTime();
        VideoView.Opened += VideoView_Opened;
        VideoView.Ended += VideoView_Ended;
        VideoView.Failed += VideoView_Failed;
        // La barra marca el clic como atendido antes de avisar: hay que pedir también los ya atendidos
        SeekSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(SeekSlider_Down), true);
        // Al soltar no se usa el aviso «Preview»: el clic llegaría después al video y lo pausaría
        SeekSlider.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(SeekSlider_Up), true);
        VolumeSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(VolumeSlider_Down), true);
        VolumeSlider.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(VolumeSlider_Up), true);
        VolumeSlider.MouseMove += VolumeSlider_MouseMove;
        ApplyVolume();
    }

    /// <summary>Ancho máximo al decodificar fotos (0 = tamaño original). Ahorra memoria en la vista previa.</summary>
    public int DecodeWidth { get; set; }

    /// <summary>Si es verdadero, los videos empiezan a reproducirse solos.</summary>
    public bool AutoPlay { get; set; }

    /// <summary>Muestra el archivo indicado (o nada si es null).</summary>
    public void Show(string? path)
    {
        Release();
        currentPath = path;
        if (path == null) return;
        DupFinder.PauseFor(2000); // que el análisis de duplicados no le quite el disco a la vista previa

        switch (GetKind(path))
        {
            case MediaKind.Image:
                try
                {
                    // Vista previa: reducida y guardada en la caché. Visor grande: la foto completa.
                    var key = DecodeWidth > 0 ? PreviewCache.Key(path, DecodeWidth) : null;
                    var img = PreviewCache.Get(key);
                    if (img == null)
                    {
                        img = LoadImage(path, DecodeWidth);
                        PreviewCache.Put(key, img);
                    }
                    ImageView.Source = img;
                }
                catch { MessageText.Text = L.T("This image could not be shown.\nTry opening it with Windows.", "No se pudo mostrar esta imagen.\nPrueba abrirla con Windows."); }
                break;

            case MediaKind.Video:
            case MediaKind.Audio:
                // El audio usa el mismo reproductor; en vez de imagen se ve una nota musical
                if (GetKind(path) == MediaKind.Audio) AudioPanel.Visibility = Visibility.Visible;
                VideoControls.Visibility = Visibility.Visible;
                ApplyVolume(); // pudo cambiarse en el otro visor
                VideoView.Open(path, AutoPlay); // en pausa muestra el primer cuadro
                SetPlaying(AutoPlay);
                timer.Start();
                break;

            case MediaKind.Blend:
            case MediaKind.Model3D:
                // Modelos 3D: sin vista previa, solo el ícono del tipo (no se lee el archivo).
                // El modelo se ve con «Ver en 3D».
                ModelIcon.Text = FileRow.IconFor(path);
                ModelIconBack.Background = FileRow.IconBrushFor(path);
                ModelName.Text = BlendFile.IsBlend(path) ? L.T("Blender model", "Modelo de Blender") : DocFile.KindName(path) ?? L.T("3D model", "Modelo 3D");
                ModelHint.Text = BlendFile.FindBlender() != null ? L.T("Use “View in 3D” to see the model.", "Usa «Ver en 3D» para ver el modelo.") : L.T("Open it with “Open”.", "Ábrelo con «Abrir».");
                ModelPanel.Visibility = Visibility.Visible;
                break;

            case MediaKind.Paint:
            {
                // Dibujos de MediBang / Krita / Clip Studio: se leen en segundo plano
                int max = DecodeWidth;
                var key = max > 0 ? PreviewCache.Key(path, max) : null;
                if (PreviewCache.Get(key) is { } cached) { ImageView.Source = cached; break; }
                MessageText.Text = L.T("Loading drawing...", "Cargando dibujo...");
                var hold = DupFinder.Hold();
                Task.Run(() => PaintFile.Load(path, max)).ContinueWith(t =>
                {
                    hold.Dispose();
                    if (t.IsCompletedSuccessfully) PreviewCache.Put(key, t.Result);
                    if (currentPath != path) return; // ya se eligió otro archivo
                    if (t.IsCompletedSuccessfully) { ImageView.Source = t.Result; MessageText.Text = ""; }
                    else MessageText.Text = L.T("This drawing could not be read.\nTry opening it with Windows.", "No se pudo leer este dibujo.\nPrueba abrirlo con Windows.");
                }, TaskScheduler.FromCurrentSynchronizationContext());
                break;
            }

            case MediaKind.Pdf:
                MessageText.Text = L.T("Loading PDF...", "Cargando PDF...");
                LoadPdf(path);
                break;

            case MediaKind.Document:
            {
                // Word y Excel: el texto o las primeras filas; si no, la miniatura guardada en el archivo
                // o la del Explorador de Windows (no abre ningún programa). Las miniaturas van a la caché.
                int size = DecodeWidth > 0 ? DecodeWidth : 1024;
                var key = PreviewCache.Key(path, size, "doc");
                if (PreviewCache.Get(key) is { } cached) { ImageView.Source = cached; break; }
                MessageText.Text = L.T("Loading preview...", "Cargando vista previa...");
                var hold = DupFinder.Hold();
                Task.Run(() =>
                {
                    object? data = null;
                    try { data = (object?)DocFile.ReadText(path) ?? DocFile.ReadTable(path); } catch { }
                    return data ?? DocFile.LoadThumbnail(path, size);
                }).ContinueWith(t =>
                {
                    hold.Dispose();
                    var data = t.IsCompletedSuccessfully ? t.Result : null;
                    if (data is BitmapSource thumb) PreviewCache.Put(key, thumb);
                    if (currentPath != path) return;
                    if (data is BitmapSource bmp) { ImageView.Source = bmp; MessageText.Text = ""; }
                    else if (data is List<DocFile.Paragraph> ps) { DocHost.Content = BuildTextPage(ps); MessageText.Text = ""; }
                    else if (data is List<string[]> rows) { DocHost.Content = BuildTable(rows); MessageText.Text = ""; }
                    else MessageText.Text = L.T($"{DocFile.KindName(path)}\n\nThis file has no preview.\nOpen it with “Open”.", $"{DocFile.KindName(path)}\n\nEste archivo no trae vista previa.\nÁbrelo con «Abrir».");
                }, TaskScheduler.FromCurrentSynchronizationContext());
                break;
            }

            default:
                MessageText.Text = IsSubstance(path)
                    ? L.T("Substance 3D Painter project.\n\nIt has no preview of the model.\nOpen it with “Open”.", "Proyecto de Substance 3D Painter.\n\nNo trae una vista previa del modelo.\nÁbrelo con «Abrir».")
                    : L.T("No preview for this file type.", "No hay vista previa para este tipo de archivo.");
                break;
        }
    }

    /// <summary>Detiene el video y libera el archivo (necesario antes de mover o borrar).</summary>
    public void Release()
    {
        timer.Stop();
        VideoView.Close();
        ImageView.Source = null;
        MessageText.Text = "";
        VideoControls.Visibility = Visibility.Collapsed;
        AudioPanel.Visibility = Visibility.Collapsed;
        ModelPanel.Visibility = Visibility.Collapsed;
        PdfControls.Visibility = Visibility.Collapsed;
        pdf = null;
        DocHost.Content = null;
        SeekSlider.Value = 0;
        SeekSlider.Maximum = 0; // que no quede la duración del archivo anterior
        TimeText.Text = "0:00 / 0:00";
        isSeeking = false;
        SetPlaying(false);
        currentPath = null;
    }

    public void TogglePlay()
    {
        if (!VideoView.HasMedia) return;
        if (isPlaying) VideoView.Pause(); else VideoView.Play();
        SetPlaying(!isPlaying);
    }

    void SetPlaying(bool playing)
    {
        isPlaying = playing;
        // Mientras suena algo, el análisis de duplicados no usa el disco (para que no haya cortes)
        if (playing) diskHold ??= DupFinder.Hold();
        else { diskHold?.Dispose(); diskHold = null; }
        PlayButton.Content = playing ? "\uF8AE" : "\uF5B0"; // pausa / reproducir
        PlayButton.Padding = new Thickness(playing ? 0 : 2, 0, 0, 0); // el triángulo se ve centrado un poco a la derecha
    }

    // ---------- Word y Excel ----------

    static readonly Brush PageInk = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37));
    static readonly Brush GridLine = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));
    static readonly Brush HeaderBg = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));

    bool Small => DecodeWidth > 0; // vista previa (chica) o visor grande

    /// <summary>Una «hoja» blanca con el texto del documento.</summary>
    UIElement BuildTextPage(List<DocFile.Paragraph> ps)
    {
        double size = Small ? 11 : 15;
        var stack = new StackPanel();
        foreach (var p in ps)
            stack.Children.Add(new TextBlock
            {
                Text = p.Text,
                TextWrapping = TextWrapping.Wrap,
                Foreground = PageInk,
                FontSize = p.Heading ? size * 1.35 : size,
                FontWeight = p.Heading ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(0, p.Heading ? size * 0.6 : 0, 0, size * 0.5),
            });
        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
            Content = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(Small ? 10 : 24),
                Padding = Small ? new Thickness(18, 16, 18, 16) : new Thickness(56, 48, 56, 48),
                MaxWidth = 820,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = stack,
            },
        };
    }

    /// <summary>Las primeras filas de la hoja como una tabla (la primera fila como encabezado).</summary>
    UIElement BuildTable(List<string[]> rows)
    {
        double size = Small ? 11 : 13;
        int cols = rows.Max(r => r.Length);
        var grid = new Grid { Background = Brushes.White };
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int c = 0; c < cols; c++)
            {
                var text = c < rows[r].Length ? rows[r][c] : "";
                var cell = new Border
                {
                    BorderBrush = GridLine,
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Background = r == 0 ? HeaderBg : Brushes.White,
                    Padding = new Thickness(6, 3, 6, 3),
                    Child = new TextBlock
                    {
                        Text = text,
                        Foreground = PageInk,
                        FontSize = size,
                        FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                        MaxWidth = Small ? 140 : 220,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = text.Length > 18 ? text : null,
                    },
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
            Content = new Border
            {
                Margin = new Thickness(Small ? 10 : 24),
                BorderBrush = GridLine,
                BorderThickness = new Thickness(1, 1, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = grid,
            },
        };
    }

    // ---------- PDF ----------

    Windows.Data.Pdf.PdfDocument? pdf;
    int pdfPage;

    string? PdfKey(string path, int page) => DecodeWidth > 0 ? PreviewCache.Key(path, DecodeWidth, "pdf" + page) : null;

    async void LoadPdf(string path)
    {
        // La primera página guardada se ve al instante; el PDF se abre igual para pasar de página
        if (PreviewCache.Get(PdfKey(path, 0)) is { } first) { ImageView.Source = first; MessageText.Text = ""; }
        using var hold = DupFinder.Hold();
        try
        {
            var doc = await DocFile.OpenPdfAsync(path);
            if (currentPath != path) return; // ya se eligió otro archivo
            pdf = doc;
            pdfPage = 0;
            await ShowPdfPage(path);
        }
        catch
        {
            if (currentPath == path)
                MessageText.Text = L.T("This PDF could not be opened.\n(It may be damaged or password-protected.)\nTry opening it with “Open”.", "No se pudo abrir este PDF.\n(Puede estar dañado o tener contraseña.)\nPrueba abrirlo con «Abrir».");
        }
    }

    async Task ShowPdfPage(string path)
    {
        if (pdf == null) return;
        var doc = pdf;
        int page = pdfPage;
        int width = DecodeWidth > 0 ? DecodeWidth : 1800;
        var key = PdfKey(path, page);
        BitmapSource? img = PreviewCache.Get(key);
        if (img == null)
        {
            try { img = await DocFile.RenderPdfPageAsync(doc, page, width); }
            catch { if (currentPath == path) MessageText.Text = L.T("This page could not be shown.", "No se pudo mostrar esta página."); return; }
            PreviewCache.Put(key, img);
        }
        if (currentPath != path || pdf != doc) return;
        ImageView.Source = img;
        MessageText.Text = "";
        int count = (int)doc.PageCount;
        PdfControls.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageText.Text = L.T($"Page {pdfPage + 1} of {count}", $"Página {pdfPage + 1} de {count}");
        PrevPageButton.IsEnabled = pdfPage > 0;
        NextPageButton.IsEnabled = pdfPage < count - 1;
    }

    /// <summary>Pasa de página en un PDF (-1 anterior, +1 siguiente). Devuelve false si no es un PDF.</summary>
    public bool MovePage(int delta)
    {
        if (pdf == null || currentPath == null) return false;
        int n = Math.Clamp(pdfPage + delta, 0, (int)pdf.PageCount - 1);
        if (n != pdfPage) { pdfPage = n; _ = ShowPdfPage(currentPath); }
        return true;
    }

    /// <summary>Flechas y AvPág/RePág: desplaza un documento o una hoja de cálculo; en un PDF pasa de página.</summary>
    public void MoveDown(int dir, bool wholePage)
    {
        if (DocHost.Content is ScrollViewer doc)
            doc.ScrollToVerticalOffset(doc.VerticalOffset + dir * (wholePage ? doc.ViewportHeight * 0.9 : 48));
        else MovePage(dir);
    }

    void PrevPage_Click(object sender, RoutedEventArgs e) => MovePage(-1);
    void NextPage_Click(object sender, RoutedEventArgs e) => MovePage(1);

    void Surface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (pdf != null && MovePage(e.Delta < 0 ? 1 : -1)) e.Handled = true;
    }

    // ---------- Fotos ----------

    internal static BitmapSource LoadImage(string path, int decodeWidth)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad; // lee todo y no deja el archivo bloqueado
        bmp.StreamSource = stream;
        if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
        bmp.EndInit();
        bmp.Freeze();

        // Las fotos de celular guardan la rotación en los datos EXIF
        double angle = 0;
        try
        {
            stream.Position = 0;
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (frame.Metadata is BitmapMetadata md && md.GetQuery("/app1/ifd/{ushort=274}") is ushort orientation)
                angle = orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        }
        catch { /* sin datos EXIF */ }

        if (angle == 0) return bmp;
        var rotated = new TransformedBitmap(bmp, new RotateTransform(angle));
        rotated.Freeze();
        return rotated;
    }

    // ---------- Videos ----------

    void VideoView_Opened()
    {
        SeekSlider.Maximum = VideoView.Duration.TotalSeconds;
        UpdateTime();
    }

    void VideoView_Ended()
    {
        VideoView.Pause();
        VideoView.Position = TimeSpan.Zero;
        SetPlaying(false);
        UpdateTime();
    }

    void VideoView_Failed()
    {
        var ext = currentPath != null ? Path.GetExtension(currentPath) : "";
        bool audio = currentPath != null && GetKind(currentPath) == MediaKind.Audio;
        Release();
        MessageText.Text = L.T($"This {(audio ? "audio" : "video")} file cannot be played ({ext}).\n", $"No se puede reproducir este {(audio ? "audio" : "video")} ({ext}).\n") +
                           L.T("Windows may not have the codec for this format.\nTry opening it with Windows.", "Puede que Windows no tenga el códec para este formato.\nPrueba abrirlo con Windows.");
    }

    void VideoView_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => TogglePlay();

    void PlayButton_Click(object sender, RoutedEventArgs e) => TogglePlay();

    void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        muted = !muted;
        ApplyVolume();
    }

    // El volumen es el mismo en la vista previa y en el visor grande, y se recuerda al cerrar la app.
    // Bajarlo a cero equivale a silenciar: al volver a activar el sonido se recupera el último nivel.
    static double volume = Math.Clamp(AppConfig.Load().Volume, 1, 100);
    static bool muted;
    bool updatingVolume;
    double volumeBeforeDrag;

    void ApplyVolume()
    {
        VideoView.Volume = volume / 100;
        VideoView.IsMuted = muted;
        updatingVolume = true;
        VolumeSlider.Value = muted ? 0 : volume;
        updatingVolume = false;
        // Altavoz con una, dos o tres ondas según el nivel; tachado si está en silencio
        MuteButton.Content = muted ? "\uE74F" : volume < 34 ? "\uE993" : volume < 67 ? "\uE994" : "\uE995";
        MuteButton.ToolTip = muted ? L.T("Unmute", "Activar el sonido") : L.T("Mute", "Silenciar");
        VolumeSlider.ToolTip = muted ? L.T("Muted", "Silenciado") : L.T($"Volume: {volume:0}%", $"Volumen: {volume:0} %");
    }

    void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingVolume) return;
        muted = e.NewValue < 1;
        if (!muted) volume = e.NewValue;
        ApplyVolume();
    }

    void VolumeSlider_Down(object sender, MouseButtonEventArgs e)
    {
        volumeBeforeDrag = volume;
        if (e.Handled) VolumeSlider.CaptureMouse(); // clic en la barra: se puede seguir arrastrando
    }

    void VolumeSlider_MouseMove(object sender, MouseEventArgs e)
    {
        if (!VolumeSlider.IsMouseCaptured || VolumeSlider.ActualWidth <= 14) return;
        const double half = 7; // medio botón redondo: la línea empieza y termina ahí
        VolumeSlider.Value = 100 * Math.Clamp((e.GetPosition(VolumeSlider).X - half) / (VolumeSlider.ActualWidth - 2 * half), 0, 1);
    }

    void VolumeSlider_Up(object sender, MouseButtonEventArgs e)
    {
        if (VolumeSlider.IsMouseCaptured) VolumeSlider.ReleaseMouseCapture();
        if (muted) volume = volumeBeforeDrag; // arrastrado hasta cero: no recordar el 1 % por el que pasó
        var cfg = AppConfig.Load();
        if (cfg.Volume == volume) return;
        cfg.Volume = volume;
        try { cfg.Save(); } catch { /* no es grave si no se guarda */ }
    }

    void VideoControls_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 480;
        Grid.SetRow(SeekPanel, narrow ? 0 : 1);
        Grid.SetColumn(SeekPanel, narrow ? 0 : 1);
        Grid.SetColumnSpan(SeekPanel, narrow ? 4 : 1);
        SeekPanel.Margin = narrow ? new Thickness(0, 0, 0, 6) : new Thickness(8, 0, 8, 0);
    }

    void SeekSlider_Down(object sender, MouseButtonEventArgs e)
    {
        isSeeking = true;
        if (e.Handled) SeekSlider.CaptureMouse(); // clic en la barra: enterarse aunque se suelte fuera de ella
    }

    void SeekSlider_Up(object sender, MouseButtonEventArgs e)
    {
        if (!isSeeking) return;
        if (SeekSlider.IsMouseCaptured) SeekSlider.ReleaseMouseCapture();
        VideoView.Position = TimeSpan.FromSeconds(SeekSlider.Value);
        isSeeking = false;
    }

    void SeekSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (isSeeking) TimeText.Text = $"{Format(TimeSpan.FromSeconds(SeekSlider.Value))} / {Format(TimeSpan.FromSeconds(SeekSlider.Maximum))}";
    }

    void UpdateTime()
    {
        if (isSeeking || !VideoView.HasMedia) return;
        var pos = VideoView.Position;
        SeekSlider.Value = Math.Min(pos.TotalSeconds, SeekSlider.Maximum);
        TimeText.Text = $"{Format(pos)} / {Format(TimeSpan.FromSeconds(SeekSlider.Maximum))}";
    }

    static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    void UserControl_Unloaded(object sender, RoutedEventArgs e) => Release();
}
