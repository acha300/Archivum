using System.Globalization;
using System.Text;

namespace OrganizadorArchivos;

/// <summary>
/// Etiquetas sugeridas según la extensión del archivo (un par por tipo).
/// Solo se proponen: nunca se ponen solas. No hay sugerencias para carpetas.
/// Si el usuario ya tiene una etiqueta con ese nombre (sin importar mayúsculas, tildes o la «s» final)
/// se usa la suya; si no, se crea al aceptar la sugerencia.
/// </summary>
public static class TagSuggestions
{
    static readonly Dictionary<string, string[]> ByExt = Build();

    static Dictionary<string, string[]> Build()
    {
        var d = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        void Add(string[] names, params string[] exts) { foreach (var e in exts) d["." + e] = names; }

        // Imágenes
        Add(new[] { "Foto", "Imagen" }, "jpg", "jpeg", "jfif", "heic", "heif");
        Add(new[] { "Imagen", "Captura" }, "png");
        Add(new[] { "Imagen", "Animación" }, "gif");
        Add(new[] { "Imagen", "Escaneo" }, "tif", "tiff");
        Add(new[] { "Imagen", "Web" }, "webp");
        Add(new[] { "Imagen", "Ícono" }, "ico");
        Add(new[] { "Imagen" }, "bmp");
        Add(new[] { "Imagen", "Vector" }, "svg", "eps");
        Add(new[] { "Foto", "RAW" }, "raw", "dng", "cr2", "cr3", "nef", "arw", "orf", "rw2");

        // Video y audio
        Add(new[] { "Video" }, "mp4", "m4v", "mov", "wmv", "avi", "mkv", "webm", "3gp", "mpg", "mpeg", "mts");
        Add(new[] { "Audio", "Música" }, "mp3", "m4a", "aac", "flac", "ogg", "opus", "wma");
        Add(new[] { "Audio", "Grabación" }, "wav", "aiff", "aif");
        Add(new[] { "Audio", "MIDI" }, "mid", "midi");

        // Office y documentos
        Add(new[] { "Documento", "Word" }, "doc", "docx", "docm", "dot", "dotx", "odt", "rtf");
        Add(new[] { "Hoja de cálculo", "Excel" }, "xls", "xlsx", "xlsm", "xlsb", "xlt", "xltx", "ods", "csv");
        Add(new[] { "Presentación", "PowerPoint" }, "ppt", "pptx", "pptm", "pps", "ppsx", "pot", "potx", "odp");
        Add(new[] { "Documento", "PDF" }, "pdf");
        Add(new[] { "Base de datos", "Access" }, "accdb", "mdb");
        Add(new[] { "Correo", "Outlook" }, "msg", "eml");
        Add(new[] { "Texto", "Notas" }, "txt", "md");

        // Adobe
        Add(new[] { "Diseño", "Photoshop" }, "psd", "psb");
        Add(new[] { "Diseño", "Illustrator" }, "ai");
        Add(new[] { "Diseño", "InDesign" }, "indd", "idml");
        Add(new[] { "Diseño", "Adobe XD" }, "xd");
        Add(new[] { "Video", "Premiere" }, "prproj");
        Add(new[] { "Video", "After Effects" }, "aep");
        Add(new[] { "Audio", "Audition" }, "sesx");
        Add(new[] { "Animación", "Animate" }, "fla");
        Add(new[] { "Foto", "Lightroom" }, "xmp", "lrcat");
        Add(new[] { "3D", "Substance" }, "spp", "sbs", "sbsar");

        // 3D y dibujo
        Add(new[] { "3D", "Blender" }, "blend");
        Add(new[] { "3D", "Modelo" }, "glb", "gltf", "fbx", "obj", "stl", "ply", "dae", "3ds", "usd", "usda", "usdc", "usdz", "abc", "x3d", "wrl");
        Add(new[] { "Dibujo", "Krita" }, "kra");
        Add(new[] { "Dibujo", "MediBang" }, "mdp");
        Add(new[] { "Dibujo", "Clip Studio" }, "clip");

        // Otros comunes
        Add(new[] { "Comprimido" }, "zip", "rar", "7z", "tar", "gz");
        Add(new[] { "Programa", "Instalador" }, "exe", "msi");
        Add(new[] { "Fuente" }, "ttf", "otf", "woff", "woff2");
        return d;
    }

    /// <summary>Los nombres de la tabla en inglés (los que no están se escriben igual).</summary>
    static readonly Dictionary<string, string> English = new()
    {
        ["Foto"] = "Photo", ["Imagen"] = "Image", ["Captura"] = "Screenshot", ["Animación"] = "Animation", ["Escaneo"] = "Scan",
        ["Ícono"] = "Icon", ["Música"] = "Music", ["Grabación"] = "Recording", ["Documento"] = "Document",
        ["Hoja de cálculo"] = "Spreadsheet", ["Presentación"] = "Presentation", ["Base de datos"] = "Database",
        ["Correo"] = "Email", ["Texto"] = "Text", ["Notas"] = "Notes", ["Diseño"] = "Design", ["Modelo"] = "Model",
        ["Dibujo"] = "Drawing", ["Comprimido"] = "Compressed", ["Programa"] = "Program", ["Instalador"] = "Installer", ["Fuente"] = "Font",
    };

    /// <summary>Nombres sugeridos para un archivo (vacío si su tipo no está en la tabla).</summary>
    public static IReadOnlyList<string> For(string path) =>
        ByExt.TryGetValue(Path.GetExtension(path), out var names) ? names : Array.Empty<string>();

    /// <summary>
    /// Sugerencias comunes a todos los archivos indicados, que no tengan ya todos.
    /// Devuelve el nombre a mostrar y la etiqueta existente equivalente (null si habría que crearla).
    /// </summary>
    public static List<(string Name, FileTag? Existing)> ForRows(IReadOnlyList<FileRow> rows, IReadOnlyList<FileTag> tags)
    {
        var result = new List<(string, FileTag?)>();
        if (rows.Count == 0 || rows.Any(r => r.IsFolder)) return result;
        IEnumerable<string> common = For(rows[0].FullPath);
        foreach (var r in rows.Skip(1)) common = common.Intersect(For(r.FullPath), StringComparer.OrdinalIgnoreCase);
        foreach (var name in common)
        {
            // Sirve la etiqueta que ya tenga en cualquiera de los dos idiomas
            var english = English.GetValueOrDefault(name, name);
            var existing = Find(name, tags) ?? Find(english, tags);
            if (existing != null && rows.All(r => r.Tags.Any(t => t.Id == existing.Id))) continue; // ya la tienen
            result.Add((existing?.Label ?? L.T(english, name), existing));
        }
        return result;
    }

    /// <summary>Etiqueta del usuario que equivale a la sugerida («foto», «Fotos», «FOTO»…).</summary>
    public static FileTag? Find(string name, IEnumerable<FileTag> tags)
    {
        var key = Normalize(name);
        FileTag? plural = null;
        foreach (var t in tags)
        {
            var k = Normalize(t.Name);
            if (k == key) return t;
            if (plural == null && (k == key + "s" || k == key + "es" || k + "s" == key)) plural = t;
        }
        return plural;
    }

    static string Normalize(string s)
    {
        var d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
