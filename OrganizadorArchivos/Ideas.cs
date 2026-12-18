using System.Text.Json;

namespace OrganizadorArchivos;

/// <summary>Una idea del panel «Ideas»: un recuadro con un título, en una posición del lienzo.</summary>
public class IdeaNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "";
    /// <summary>Esquina superior izquierda, en coordenadas del lienzo (sin zoom).</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public string Color { get; set; } = ColorUtil.Palette[0];
    /// <summary>
    /// Archivos enlazados a la idea (el Id de cada archivo en biblioteca.json). El Id no cambia aunque el archivo
    /// se renombre o se mueva, así que el enlace no se pierde.
    /// </summary>
    public List<string> Files { get; set; } = new();
    /// <summary>Nota de la idea (puede tener varias líneas). Vacía = sin nota.</summary>
    public string Note { get; set; } = "";
    public const int MaxNoteLength = 2000;
}

/// <summary>Una conexión entre dos ideas (sin dirección).</summary>
public class IdeaLink
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    public bool Joins(string a, string b) => From == a && To == b || From == b && To == a;
}

/// <summary>Una pestaña del panel «Ideas»: su nombre, sus ideas, sus conexiones y su vista.</summary>
public class IdeaBoard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    public List<IdeaNode> Nodes { get; set; } = new();
    public List<IdeaLink> Links { get; set; } = new();
    /// <summary>Última vista del lienzo (zoom y desplazamiento). Zoom 0 = nunca se guardó.</summary>
    public double Zoom { get; set; }
    public double PanX { get; set; }
    public double PanY { get; set; }

    public IdeaNode? Node(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>Quita conexiones repetidas o hacia ideas que ya no existen.</summary>
    public void Clean()
    {
        var seen = new HashSet<string>();
        Nodes.RemoveAll(n => string.IsNullOrEmpty(n.Id) || !seen.Add(n.Id));
        foreach (var n in Nodes)
        {
            n.Files = (n.Files ?? new()).Where(f => !string.IsNullOrEmpty(f)).Distinct().ToList();
            n.Note ??= "";
        }
        var pairs = new HashSet<string>();
        Links.RemoveAll(l => l.From == l.To || !seen.Contains(l.From) || !seen.Contains(l.To)
            || !pairs.Add(string.CompareOrdinal(l.From, l.To) < 0 ? l.From + "|" + l.To : l.To + "|" + l.From));
    }

    /// <summary>Solo las ideas y conexiones (sin la vista), para deshacer y rehacer.</summary>
    public string Snapshot() => JsonSerializer.Serialize(new IdeaBoard { Nodes = Nodes, Links = Links });

    public void Restore(string snapshot)
    {
        var b = JsonSerializer.Deserialize<IdeaBoard>(snapshot)!;
        Nodes = b.Nodes;
        Links = b.Links;
    }
}

/// <summary>
/// Contenido de ideas.json, que se guarda en la carpeta principal junto a biblioteca.json: las pestañas de ideas.
/// Va en un archivo aparte para que el índice de los archivos nunca dependa de las ideas.
/// </summary>
public class IdeaBook
{
    public const string FileName = "ideas.json";
    public const int MaxNameLength = 60;
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public List<IdeaBoard> Boards { get; set; } = new();
    /// <summary>Id de la pestaña que estaba abierta.</summary>
    public string? Active { get; set; }

    public static string DefaultName => "Ideas";

    /// <summary>La pestaña abierta (siempre hay al menos una).</summary>
    public IdeaBoard Current => Boards.FirstOrDefault(b => b.Id == Active) ?? Boards[0];

    public IdeaBoard? BoardOf(string nodeId) => Boards.FirstOrDefault(b => b.Node(nodeId) != null);

    void Clean()
    {
        Boards ??= new();
        var seen = new HashSet<string>();
        Boards.RemoveAll(b => b == null);
        foreach (var b in Boards)
        {
            b.Nodes ??= new();
            b.Links ??= new();
            if (string.IsNullOrEmpty(b.Id) || !seen.Add(b.Id)) { b.Id = Guid.NewGuid().ToString("N"); seen.Add(b.Id); }
            b.Name = string.IsNullOrWhiteSpace(b.Name) ? DefaultName : b.Name.Trim();
            b.Clean();
        }
        if (Boards.Count == 0) Boards.Add(new IdeaBoard { Name = DefaultName });
        if (Boards.All(b => b.Id != Active)) Active = Boards[0].Id;
    }

    /// <summary>
    /// Lee las ideas de la biblioteca. Si el archivo está dañado, lo conserva con otro nombre y empieza vacío;
    /// <paramref name="problem"/> explica lo que pasó. Un ideas.json de antes (sin pestañas) pasa a ser la pestaña «Ideas».
    /// </summary>
    public static IdeaBook Load(string root, out string? problem)
    {
        problem = null;
        var path = Path.Combine(root, FileName);
        var book = new IdeaBook();
        if (File.Exists(path))
        {
            try
            {
                var json = File.ReadAllText(path);
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
                    if (doc.RootElement.TryGetProperty(nameof(Boards), out _))
                        book = JsonSerializer.Deserialize<IdeaBook>(json) ?? new IdeaBook();
                    else if (JsonSerializer.Deserialize<IdeaBoard>(json) is { } old)
                    {
                        old.Name = DefaultName;
                        book.Boards.Add(old);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                var copy = $"ideas.damaged-{DateTime.Now:yyyyMMdd-HHmmss}.json";
                try { File.Copy(path, Path.Combine(root, copy)); }
                catch { copy = FileName; }
                problem = L.T($"The ideas file could not be read. A copy was kept as “{copy}”.",
                              $"No se pudo leer el archivo de ideas. Se guardó una copia como «{copy}».");
                book = new IdeaBook();
            }
        }
        book.Clean();
        return book;
    }

    public void Save(string root)
    {
        var path = Path.Combine(root, FileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }
}
