using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>Etiqueta personalizada (nombre + color).</summary>
public class FileTag
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Color { get; set; } = "#2563EB";

    [JsonIgnore]
    public Brush Brush => ColorUtil.ToBrush(Color);

    /// <summary>Etiqueta única: no puede ir junto con otras («carpeta»).</summary>
    [JsonIgnore]
    public bool IsUnique => Name.Trim().Equals(UniqueName, StringComparison.CurrentCultureIgnoreCase);

    public const string UniqueName = "carpeta";

    /// <summary>Etiqueta base «Favorito»: se combina con otras, pero solo en archivos (no en carpetas).</summary>
    [JsonIgnore]
    public bool IsFavorite => Name.Trim().Equals(FavoriteName, StringComparison.CurrentCultureIgnoreCase);

    public const string FavoriteName = "Favorito";

    // Las etiquetas base se guardan siempre con el mismo nombre; en pantalla salen en el idioma de la app
    const string UniqueNameEn = "folder", FavoriteNameEn = "Favorite";

    /// <summary>Nombre para mostrar.</summary>
    [JsonIgnore]
    public string Label => L.Spanish ? Name : IsUnique ? UniqueNameEn : IsFavorite ? FavoriteNameEn : Name;

    /// <summary>¿Se llama así, como se guarda o como se ve en pantalla?</summary>
    public bool IsNamed(string name) =>
        Name.Trim().Equals(name, StringComparison.CurrentCultureIgnoreCase) || Label.Equals(name, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Etiquetas base («carpeta» y «Favorito»): fijas, no se pueden renombrar, fusionar ni eliminar.</summary>
    [JsonIgnore]
    public bool IsBase => IsUnique || IsFavorite;

    public static bool IsBaseName(string name) =>
        new[] { UniqueName, FavoriteName, UniqueNameEn, FavoriteNameEn }.Contains(name.Trim(), StringComparer.CurrentCultureIgnoreCase);

    public override string ToString() => Label;
}

/// <summary>Reglas de la etiqueta única «carpeta».</summary>
public static class TagRules
{
    /// <summary>
    /// ¿Se puede poner (o quitar) la etiqueta? Quitar siempre se puede.
    /// Si ya está confirmado (fuera de «Nuevos»), «carpeta» no se puede mezclar: hay que quitar primero.
    /// </summary>
    public static bool CanToggle(IReadOnlyCollection<FileTag> current, FileTag tag, bool confirmed, bool isFolder = false)
    {
        if (current.Any(t => t.Id == tag.Id)) return true;        // quitar siempre se puede
        if (tag.IsFavorite && isFolder) return false;              // las carpetas no son favoritas
        if (!confirmed) return true;
        return tag.IsUnique ? current.Count == 0 : !current.Any(t => t.IsUnique);
    }

    /// <summary>Por qué no se puede poner (para el globo de ayuda).</summary>
    public static string BlockReason(FileTag tag, bool isFolder = false) =>
        tag.IsFavorite && isFolder ? L.T($"Folders cannot have “Favorite”; only files can.", $"Las carpetas no pueden tener «{FileTag.FavoriteName}»; solo los archivos.")
        : tag.IsUnique ? L.T($"Already confirmed with other tags: remove them first to apply “folder”.", $"Ya está confirmado con otras etiquetas: quítalas primero para poner «{FileTag.UniqueName}».")
        : L.T($"Already confirmed as “folder”: remove that tag first.", $"Ya está confirmado como «{FileTag.UniqueName}»: quítale esa etiqueta primero.");

    /// <summary>Pone la etiqueta respetando que «carpeta» va sola (sin confirmar: la reemplaza).</summary>
    public static List<string> Add(List<string> ids, FileTag tag, IDictionary<string, FileTag> all)
    {
        if (tag.IsUnique) return new List<string> { tag.Id };
        var result = ids.Where(id => !(all.TryGetValue(id, out var t) && t.IsUnique)).ToList();
        if (!result.Contains(tag.Id)) result.Add(tag.Id);
        return result;
    }

    /// <summary>Suma las etiquetas de otros archivos sin mezclar «carpeta» con las demás. Nunca quita las que ya tenía.</summary>
    public static List<string> Merge(List<string> ids, IEnumerable<string> others, IDictionary<string, FileTag> all)
    {
        bool Unique(string id) => all.TryGetValue(id, out var t) && t.IsUnique;
        if (ids.Any(Unique)) return ids;
        var extra = others.Where(id => !ids.Contains(id)).Distinct().ToList();
        if (ids.Count > 0 || extra.Any(id => !Unique(id))) extra.RemoveAll(Unique);
        return ids.Concat(extra).ToList();
    }
}

/// <summary>Un archivo guardado dentro de su carpeta principal.</summary>
public class FileEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Ruta relativa a su carpeta principal, p. ej. "foto.jpg" o "Vacaciones\playa\foto.jpg".</summary>
    public string FileName { get; set; } = "";
    /// <summary>Carpeta principal donde está (p. ej. "2026" o "Fotos"). En biblioteca.json se sigue llamando «Year».</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(FolderNameConverter))]
    public string Year { get; set; } = "";
    public List<string> TagIds { get; set; } = new();
    public DateTime AddedAt { get; set; } = DateTime.Now;
    /// <summary>Ya tiene etiquetas pero sigue en «Nuevos» hasta que se pulse «Confirmar».</summary>
    public bool Pending { get; set; }
    /// <summary>Nota corta (texto plano, máximo <see cref="MaxNoteLength"/> caracteres). Se guarda aquí, no en el archivo.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    public const int MaxNoteLength = 300;

    /// <summary>Archivado: oculto en la app (no se mueve ni se borra). Solo archivos.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Archived { get; set; }

    // ---- Detección de duplicados (se calculan en segundo plano) ----
    /// <summary>SHA-256 del contenido. Solo se calcula si hay otro archivo del mismo tamaño.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Hash { get; set; }
    /// <summary>Hash perceptual (imágenes): dos fotos parecidas tienen hashes con pocos bits distintos.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ulong? PHash { get; set; }
    /// <summary>Tamaño y fecha de modificación del archivo cuando se calcularon los hashes (si cambian, se recalculan).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long HashSize { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long HashTime { get; set; }

    // ---- Para reconocer el archivo si se mueve o renombra desde el Explorador ----
    /// <summary>Tamaño, fecha de modificación y de creación (UTC, en ticks) la última vez que se revisó el disco.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DiskSize { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DiskTime { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DiskCreated { get; set; }
    /// <summary>Desde cuándo no se encuentra (solo en <see cref="Library.MissingFiles"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DateTime? MissingSince { get; set; }
}

/// <summary>Datos de una carpeta (sus propias etiquetas). Las carpetas existen en el disco;
/// aquí solo se guarda lo que el disco no sabe.</summary>
public class FolderEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Ruta relativa a su carpeta principal, p. ej. "Vacaciones" o "Vacaciones\playa".</summary>
    public string Path { get; set; } = "";
    /// <summary>Carpeta principal donde está (p. ej. "2026" o "Fotos"). En biblioteca.json se sigue llamando «Year».</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(FolderNameConverter))]
    public string Year { get; set; } = "";
    public List<string> TagIds { get; set; } = new();
    public DateTime AddedAt { get; set; } = DateTime.Now;
    /// <summary>Ya tiene etiquetas pero sigue en «Nuevos» hasta que se pulse «Confirmar».</summary>
    public bool Pending { get; set; }
    /// <summary>Fecha de creación en el disco (UTC, en ticks): sirve para reconocerla si se mueve o renombra.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long DiskCreated { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public DateTime? MissingSince { get; set; }
}

/// <summary>
/// Nombre de una carpeta principal. Las versiones anteriores guardaban un número (el año): se lee igual, y los nombres
/// que son un año se siguen guardando como número para que esas versiones puedan abrir la biblioteca.
/// </summary>
public class FolderNameConverter : System.Text.Json.Serialization.JsonConverter<string>
{
    public override string Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) =>
        reader.TokenType == System.Text.Json.JsonTokenType.Number
            ? reader.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture)
            : reader.GetString() ?? "";

    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options)
    {
        // Solo si al leerlo vuelve a quedar igual («0950» no es lo mismo que 950)
        if (value.Length == 4 && value[0] is '1' or '2' && value.All(char.IsAsciiDigit)) writer.WriteNumberValue(int.Parse(value));
        else writer.WriteStringValue(value);
    }
}

public class FolderNameListConverter : System.Text.Json.Serialization.JsonConverter<List<string>>
{
    static readonly FolderNameConverter One = new();

    public override List<string> Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options)
    {
        var list = new List<string>();
        if (reader.TokenType != System.Text.Json.JsonTokenType.StartArray) throw new System.Text.Json.JsonException();
        while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndArray)
            list.Add(One.Read(ref reader, typeof(string), options));
        return list;
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, List<string> value, System.Text.Json.JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var name in value) One.Write(writer, name, options);
        writer.WriteEndArray();
    }
}

/// <summary>Contenido de biblioteca.json (se guarda en la carpeta principal).</summary>
public class Library
{
    /// <summary>Las carpetas principales. Antes solo podían ser años, y por eso se llaman «Years».</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(FolderNameListConverter))]
    public List<string> Years { get; set; } = new();
    public List<FileTag> Tags { get; set; } = new();
    public List<FileEntry> Files { get; set; } = new();
    public List<FolderEntry> Folders { get; set; } = new();
    /// <summary>Datos de lo que ya no se encuentra en el disco. Se guardan un tiempo por si reaparece en otro lugar.</summary>
    public List<FileEntry> MissingFiles { get; set; } = new();
    public List<FolderEntry> MissingFolders { get; set; } = new();
    /// <summary>Ya se pasaron a la carpeta las etiquetas que versiones anteriores ponían en cada archivo.</summary>
    public bool FolderTagsMigrated { get; set; }
    /// <summary>Pares de archivos que el usuario marcó como «no son duplicados» ("idA|idB", ordenados).</summary>
    public List<string> DupIgnored { get; set; } = new();
}

/// <summary>Configuración del programa (recuerda la carpeta principal).</summary>
public class AppConfig
{
    public string? RootFolder { get; set; }
    /// <summary>true = RootFolder es la carpeta principal tal cual; false = guardado por una versión anterior (puede ser la que la contiene).</summary>
    public bool RootIsExact { get; set; }
    public bool DarkMode { get; set; }
    /// <summary>Panel de etiquetas: true = diagrama de pastel, false = burbujas.</summary>
    public bool TagsPie { get; set; }
    /// <summary>Ya se explicó que archivar no protege los archivos (el aviso sale una sola vez).</summary>
    public bool ArchiveInfoShown { get; set; }
    /// <summary>Qué tan parecidas deben ser dos imágenes para ser «posible duplicado»: 0 estricto, 1 normal, 2 amplio.</summary>
    public int DupLevel { get; set; } = 1;
    /// <summary>Idioma de la app: "en" (el principal) o "es".</summary>
    public string Language { get; set; } = "en";
    /// <summary>Carpeta de destino de un traslado de la carpeta principal que quedó a medias (null = ninguno).</summary>
    public string? PendingMove { get; set; }
    /// <summary>Mostrar las etiquetas sugeridas según el tipo de archivo en la vista previa.</summary>
    public bool TagSuggestions { get; set; } = true;
    /// <summary>Ideas: al soltar una idea arrastrada sigue un poco con el impulso que llevaba.</summary>
    public bool IdeasInertia { get; set; } = true;
    /// <summary>Volumen de videos y audios, de 1 a 100.</summary>
    public double Volume { get; set; } = 50;

    static string ConfigPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "OrganizadorArchivos", "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath)) ?? new();
        }
        catch { /* configuración dañada: empezar de cero */ }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this));
    }
}

/// <summary>Etiqueta con estado marcado/no marcado, para los selectores.</summary>
public class TagChoice : INotifyPropertyChanged
{
    bool isChecked;

    public TagChoice(FileTag tag, bool isChecked)
    {
        FileTag = tag;
        this.isChecked = isChecked;
    }

    public FileTag FileTag { get; }

    /// <summary>Texto de ayuda (p. ej. el atajo de teclado).</summary>
    public string? Hint { get; set; }

    /// <summary>Nombre + atajo (o por qué está bloqueada), para el globo de ayuda.</summary>
    public string Tip => !isEnabled ? TagRules.BlockReason(FileTag, FileTag.IsFavorite)
        : Hint == null ? FileTag.Label : $"{FileTag.Label} · {Hint}";

    bool isEnabled = true;
    /// <summary>Apagada cuando la regla de «carpeta» no deja ponerla.</summary>
    public bool IsEnabled
    {
        get => isEnabled;
        set
        {
            if (isEnabled == value) return;
            isEnabled = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Tip)));
        }
    }

    public bool IsChecked
    {
        get => isChecked;
        set
        {
            if (isChecked == value) return;
            isChecked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Fila de la lista: un archivo o una carpeta.</summary>
public class FileRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Nota del archivo (las carpetas no tienen).</summary>
    public string? Note => Entry?.Note;
    public System.Windows.Visibility NoteVisibility =>
        string.IsNullOrWhiteSpace(Note) ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public bool IsArchived => Entry?.Archived == true;
    public System.Windows.Visibility ArchivedVisibility =>
        IsArchived ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    /// <summary>Avisa a la lista que la nota cambió (para mostrar u ocultar el ícono).</summary>
    public void NotifyNote()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Note)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NoteVisibility)));
    }

    /// <summary>Fila de archivo.</summary>
    public FileRow(FileEntry entry, string fullPath, List<FileTag> tags)
    {
        Entry = entry;
        FullPath = fullPath;
        Tags = tags;
        RelativePath = entry.FileName;
        Year = entry.Year;
        AddedAt = entry.AddedAt;
        try { SizeText = FormatSize(new FileInfo(fullPath).Length); }
        catch { SizeText = "—"; }
    }

    /// <summary>Fila de carpeta.</summary>
    public FileRow(string year, string relativePath, string fullPath, FolderEntry? folder, List<FileTag> tags, int fileCount)
    {
        FolderInfo = folder;
        FullPath = fullPath;
        Tags = tags;
        RelativePath = relativePath;
        Year = year;
        AddedAt = folder?.AddedAt ?? SafeCreationTime(fullPath);
        FileCount = fileCount;
        SizeText = fileCount == 1 ? L.T("1 file", "1 archivo") : L.T($"{fileCount} files", $"{fileCount} archivos");
    }

    /// <summary>Datos del archivo (null si es carpeta).</summary>
    public FileEntry? Entry { get; }
    /// <summary>Datos guardados de la carpeta (puede ser null si la carpeta no tiene etiquetas).</summary>
    public FolderEntry? FolderInfo { get; }
    public bool IsFolder => Entry == null;
    public int FileCount { get; }
    public string FullPath { get; }
    public List<FileTag> Tags { get; }
    /// <summary>Ruta relativa a su carpeta principal.</summary>
    public string RelativePath { get; }
    public string Name => System.IO.Path.GetFileName(RelativePath);
    /// <summary>Subcarpeta donde está, dentro de su carpeta principal ("" si está directamente en ella).</summary>
    public string Folder => System.IO.Path.GetDirectoryName(RelativePath) ?? "";
    /// <summary>Carpeta principal donde está.</summary>
    public string Year { get; }
    public DateTime AddedAt { get; }
    public string DateText => L.DayTime(AddedAt);
    public string SizeText { get; }
    /// <summary>Ícono (Segoe MDL2 Assets) y color según el tipo: carpeta, foto, video, Blender, dibujo u otro.</summary>
    public string Icon => IconOf(Kind);
    public Brush IconBrush => BrushOf(Kind);

    /// <summary>Ícono del tipo de un archivo (el mismo de la lista).</summary>
    public static string IconFor(string path) => IconOf(KindOf(path));
    public static Brush IconBrushFor(string path) => BrushOf(KindOf(path));

    static string IconOf(string kind) => kind switch
    {
        "folder" => "\uED25",
        "image" => "\uEB9F",
        "video" => "\uE714",
        "audio" => "\uEC4F",
        "pdf" => "\uEA90",
        "word" => "\uE8A5",
        "excel" => "\uE80A",
        "ppt" => "\uE7F4",
        "office" => "\uE8A5",
        "model3d" => "\uF158",
        "blend" => "\uF158",
        "paint" => "\uE790",
        "substance" => "\uE81E", // capas: proyecto de texturas por capas
        "archive" => "\uE7B8", // caja: archivo comprimido (.zip y .rar)
        _ => "\uE7C3",
    };
    static Brush BrushOf(string kind) => kind switch
    {
        "folder" => FolderBrush,
        "image" => ImageBrush,
        "video" => VideoBrush,
        "audio" => AudioBrush,
        "pdf" => PdfBrush,
        "word" => WordBrush,
        "excel" => ExcelBrush,
        "ppt" => PptBrush,
        "office" => OfficeBrush,
        "model3d" => Model3DBrush,
        "blend" => BlendBrush,
        "paint" => PaintBrush,
        "substance" => SubstanceBrush,
        "archive" => ArchiveBrush,
        _ => DocBrush,
    };

    string Kind => IsFolder ? "folder" : KindOf(FullPath);

    /// <summary>Comprimidos: el mismo ícono para .zip y .rar.</summary>
    static bool IsArchive(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".rar";

    static string KindOf(string path) => IsArchive(path) ? "archive" : MediaViewer.GetKind(path) switch
    {
        MediaKind.Image => "image",
        MediaKind.Video => "video",
        MediaKind.Audio => "audio",
        MediaKind.Pdf or MediaKind.Document or MediaKind.Model3D => DocFile.Category(path) ?? "other",
        MediaKind.Blend => "blend",
        MediaKind.Paint => "paint",
        _ => MediaViewer.IsSubstance(path) ? "substance" : "other",
    };

    static readonly Brush FolderBrush = ColorUtil.ToBrush("#E8A317");
    static readonly Brush AudioBrush = ColorUtil.ToBrush("#0EA5E9");
    static readonly Brush PdfBrush = ColorUtil.ToBrush("#EF4444");
    static readonly Brush WordBrush = ColorUtil.ToBrush("#3B82F6");
    static readonly Brush ExcelBrush = ColorUtil.ToBrush("#22C55E");
    static readonly Brush PptBrush = ColorUtil.ToBrush("#F59E0B");
    static readonly Brush OfficeBrush = ColorUtil.ToBrush("#6366F1");
    static readonly Brush Model3DBrush = ColorUtil.ToBrush("#14B8A6");
    static readonly Brush ImageBrush = ColorUtil.ToBrush("#10B981");
    static readonly Brush VideoBrush = ColorUtil.ToBrush("#8B5CF6");
    static readonly Brush BlendBrush = ColorUtil.ToBrush("#F97316");
    static readonly Brush PaintBrush = ColorUtil.ToBrush("#EC4899");
    static readonly Brush SubstanceBrush = ColorUtil.ToBrush("#E11D48");
    static readonly Brush ArchiveBrush = ColorUtil.ToBrush("#B7791F");
    static readonly Brush DocBrush = ColorUtil.ToBrush("#8B93A1");

    static DateTime SafeCreationTime(string path)
    {
        try { return Directory.GetCreationTime(path); } catch { return DateTime.Now; }
    }

    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double size = bytes;
        int u = 0;
        while (size >= 1024 && u < units.Length - 1) { size /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{size:0.#} {units[u]}";
    }
}

/// <summary>Una carpeta principal en la barra lateral (Year null = todas), con lo que pesa.</summary>
public class YearItem(string? year, string label) : INotifyPropertyChanged
{
    public string? Year { get; } = year;
    public string Label { get; } = label;
    string sizeText = "";
    /// <summary>Lo que pesa en total ("" mientras se calcula).</summary>
    public string SizeText
    {
        get => sizeText;
        set
        {
            if (sizeText == value) return;
            sizeText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SizeText)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
    public override string ToString() => Label; // lo que lee el narrador de Windows
}

/// <summary>Un tramo de la ruta actual ("2025 › Vacaciones › playa").</summary>
public record Crumb(string Label, string? Year, string Path, bool First, bool Last)
{
    public System.Windows.Visibility SeparatorVisibility =>
        First ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
    public System.Windows.FontWeight Weight =>
        Last ? System.Windows.FontWeights.SemiBold : System.Windows.FontWeights.Normal;
}

public record PaletteColor(string Hex)
{
    public Brush Brush => ColorUtil.ToBrush(Hex);
}

public static class ColorUtil
{
    /// <summary>Paleta fija de 8 tonos apagados para las etiquetas (las que ya existían conservan su color).</summary>
    public static readonly string[] Palette =
    {
        "#5B7FA6", // azul pizarra
        "#6E9A78", // verde salvia
        "#B08A5A", // ocre
        "#A86A6A", // terracota
        "#8C7AA8", // lavanda
        "#5E9A9A", // verde azulado
        "#B07A94", // malva
        "#7D8794", // gris azulado
    };

    /// <summary>8 tonos vivos, para elegir a mano (las etiquetas nuevas siguen usando la paleta apagada).</summary>
    public static readonly string[] Vivid =
    {
        "#EF4444", // rojo
        "#F97316", // naranja
        "#EAB308", // amarillo
        "#22C55E", // verde
        "#06B6D4", // cian
        "#3B82F6", // azul
        "#8B5CF6", // violeta
        "#EC4899", // rosa
    };

    /// <summary>Dorado apagado (el de antes de «Favorito») y dorado vivo (el de «Favorito» ahora).</summary>
    public const string GoldMuted = "#B8963E", Gold = "#D4AF37";

    /// <summary>
    /// Todos los colores que se pueden elegir, 9 por fila: arriba los apagados y abajo los vivos,
    /// cada fila termina con su dorado. Los dorados no se asignan solos a etiquetas nuevas.
    /// </summary>
    public static IEnumerable<string> AllColors => Palette.Append(GoldMuted).Concat(Vivid).Append(Gold);

    /// <summary>Colores por fila en las cuadrículas de colores.</summary>
    public const int PerRow = 9;

    public static string NextColor(int index) => Palette[index % Palette.Length];

    public static Brush ToBrush(string hex)
    {
        try
        {
            var brush = new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch
        {
            return Brushes.Gray;
        }
    }
}

/// <summary>Reglas para el nombre de una etiqueta.</summary>
public static class TagNames
{
    public const int MaxLength = 30;

    /// <summary>Devuelve el problema del nombre, o null si es válido.</summary>
    /// <param name="except">Etiqueta que se está renombrando (no cuenta como repetida).</param>
    public static string? Validate(string name, IEnumerable<FileTag> existing, FileTag? except = null)
    {
        name = name.Trim();
        if (name.Length == 0) return L.T("Enter a name for the tag.", "Escribe un nombre para la etiqueta.");
        if (name.Length > MaxLength) return L.T($"The name can have at most {MaxLength} characters.", $"El nombre puede tener como máximo {MaxLength} caracteres.");
        var same = existing.FirstOrDefault(t => t != except && t.IsNamed(name));
        if (same != null) return L.T($"A tag named “{same.Label}” already exists.", $"Ya existe una etiqueta llamada «{same.Name}».");
        return null;
    }
}