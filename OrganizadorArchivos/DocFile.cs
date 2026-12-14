using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace OrganizadorArchivos;

/// <summary>
/// PDF, documentos de Office y modelos 3D (glb, fbx, obj...):
/// qué tipo son, cómo se llaman y de dónde sacar una vista previa.
/// </summary>
public static class DocFile
{
    // Categoría (para el ícono) y nombre que se muestra
    static readonly Dictionary<string, (string Cat, string Name)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ("pdf", "PDF"),

        [".doc"] = ("word", L.T("Word document", "Documento de Word")), [".docx"] = ("word", L.T("Word document", "Documento de Word")),
        [".docm"] = ("word", L.T("Word document", "Documento de Word")), [".dot"] = ("word", L.T("Word template", "Plantilla de Word")),
        [".dotx"] = ("word", L.T("Word template", "Plantilla de Word")), [".rtf"] = ("word", L.T("RTF document", "Documento RTF")),
        [".odt"] = ("word", L.T("Text document (OpenDocument)", "Documento de texto (OpenDocument)")),

        [".xls"] = ("excel", L.T("Excel spreadsheet", "Hoja de Excel")), [".xlsx"] = ("excel", L.T("Excel spreadsheet", "Hoja de Excel")),
        [".xlsm"] = ("excel", L.T("Excel spreadsheet", "Hoja de Excel")), [".xlsb"] = ("excel", L.T("Excel spreadsheet", "Hoja de Excel")),
        [".xlt"] = ("excel", L.T("Excel template", "Plantilla de Excel")), [".xltx"] = ("excel", L.T("Excel template", "Plantilla de Excel")),
        [".csv"] = ("excel", L.T("CSV table", "Tabla CSV")), [".ods"] = ("excel", L.T("Spreadsheet (OpenDocument)", "Hoja de cálculo (OpenDocument)")),

        [".ppt"] = ("ppt", L.T("PowerPoint presentation", "Presentación de PowerPoint")), [".pptx"] = ("ppt", L.T("PowerPoint presentation", "Presentación de PowerPoint")),
        [".pptm"] = ("ppt", L.T("PowerPoint presentation", "Presentación de PowerPoint")), [".pps"] = ("ppt", L.T("PowerPoint presentation", "Presentación de PowerPoint")),
        [".ppsx"] = ("ppt", L.T("PowerPoint presentation", "Presentación de PowerPoint")), [".pot"] = ("ppt", L.T("PowerPoint template", "Plantilla de PowerPoint")),
        [".potx"] = ("ppt", L.T("PowerPoint template", "Plantilla de PowerPoint")), [".odp"] = ("ppt", L.T("Presentation (OpenDocument)", "Presentación (OpenDocument)")),

        [".pub"] = ("office", L.T("Publisher document", "Publicación de Publisher")), [".vsd"] = ("office", L.T("Visio diagram", "Diagrama de Visio")),
        [".vsdx"] = ("office", L.T("Visio diagram", "Diagrama de Visio")), [".accdb"] = ("office", L.T("Access database", "Base de datos de Access")),
        [".mdb"] = ("office", L.T("Access database", "Base de datos de Access")), [".one"] = ("office", L.T("OneNote notebook", "Bloc de OneNote")),
        [".msg"] = ("office", L.T("Outlook email", "Correo de Outlook")),

        [".glb"] = ("model3d", L.T("3D model (GLB)", "Modelo 3D (GLB)")), [".gltf"] = ("model3d", L.T("3D model (glTF)", "Modelo 3D (glTF)")),
        [".fbx"] = ("model3d", L.T("3D model (FBX)", "Modelo 3D (FBX)")), [".obj"] = ("model3d", L.T("3D model (OBJ)", "Modelo 3D (OBJ)")),
        [".stl"] = ("model3d", L.T("3D model (STL)", "Modelo 3D (STL)")), [".ply"] = ("model3d", L.T("3D model (PLY)", "Modelo 3D (PLY)")),
        [".dae"] = ("model3d", L.T("3D model (Collada)", "Modelo 3D (Collada)")), [".3ds"] = ("model3d", L.T("3D model (3DS)", "Modelo 3D (3DS)")),
        [".usd"] = ("model3d", L.T("3D model (USD)", "Modelo 3D (USD)")), [".usda"] = ("model3d", L.T("3D model (USD)", "Modelo 3D (USD)")),
        [".usdc"] = ("model3d", L.T("3D model (USD)", "Modelo 3D (USD)")), [".usdz"] = ("model3d", L.T("3D model (USDZ)", "Modelo 3D (USDZ)")),
        [".abc"] = ("model3d", L.T("3D model (Alembic)", "Modelo 3D (Alembic)")), [".x3d"] = ("model3d", L.T("3D model (X3D)", "Modelo 3D (X3D)")),
        [".wrl"] = ("model3d", L.T("3D model (VRML)", "Modelo 3D (VRML)")),
    };

    /// <summary>"pdf", "word", "excel", "ppt", "office", "model3d" o null si no es de estos tipos.</summary>
    public static string? Category(string path) =>
        Types.TryGetValue(Path.GetExtension(path), out var t) ? t.Cat : null;

    public static string? KindName(string path) =>
        Types.TryGetValue(Path.GetExtension(path), out var t) ? t.Name : null;

    public static bool IsPdf(string path) => Category(path) == "pdf";
    public static bool IsModel3D(string path) => Category(path) == "model3d";
    public static bool IsOffice(string path) => Category(path) is "word" or "excel" or "ppt" or "office";

    // ---------- PDF ----------

    /// <summary>Abre un PDF (se lee a memoria para no dejar el archivo bloqueado).</summary>
    public static async Task<Windows.Data.Pdf.PdfDocument> OpenPdfAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        return await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(new MemoryStream(bytes).AsRandomAccessStream());
    }

    /// <summary>Dibuja una página del PDF con el ancho indicado (en píxeles).</summary>
    public static async Task<BitmapSource> RenderPdfPageAsync(Windows.Data.Pdf.PdfDocument doc, int index, int width)
    {
        using var page = doc.GetPage((uint)index);
        using var ras = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var opts = new Windows.Data.Pdf.PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Clamp(width, 200, 3000),
            DestinationHeight = (uint)Math.Clamp(width * page.Size.Height / Math.Max(1, page.Size.Width), 200, 4500),
        };
        await page.RenderToStreamAsync(ras, opts);
        using var s = ras.AsStreamForRead();
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = s;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    // ---------- Texto de Word y tabla de Excel (para la vista previa) ----------

    public record Paragraph(string Text, bool Heading);

    /// <summary>Párrafos de un .docx / .odt (hasta unos 8000 caracteres). Null si no se puede leer.</summary>
    public static List<Paragraph>? ReadText(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".docx" or ".docm" or ".dotx" or ".odt")) return null;
        using var zip = ZipFile.OpenRead(path);
        bool odt = ext == ".odt";
        var entry = zip.GetEntry(odt ? "content.xml" : "word/document.xml");
        if (entry == null) return null;

        var result = new List<Paragraph>();
        int chars = 0;
        var sb = new System.Text.StringBuilder();
        bool heading = false;
        using var r = System.Xml.XmlReader.Create(entry.Open(), new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore });
        while (r.Read() && chars < 8000)
        {
            if (r.NodeType == System.Xml.XmlNodeType.Element)
            {
                var n = r.LocalName;
                if (odt ? n is "p" or "h" : n == "p") { sb.Clear(); heading = odt && n == "h"; if (r.IsEmptyElement) result.Add(new("", false)); }
                else if (!odt && n == "pStyle")
                {
                    var v = r.GetAttribute("val", r.NamespaceURI) ?? r.GetAttribute("w:val") ?? "";
                    heading = v.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) || v.StartsWith("Ttulo", StringComparison.OrdinalIgnoreCase)
                              || v.StartsWith("Title", StringComparison.OrdinalIgnoreCase) || v.StartsWith("Titulo", StringComparison.OrdinalIgnoreCase);
                }
                else if (n == "tab") sb.Append('\t');
                else if (n is "br" or "line-break") sb.Append('\n');
                else if (n == "s" && odt) sb.Append(' ');
                else if (n == "t" && !odt && !r.IsEmptyElement) sb.Append(r.ReadElementContentAsString());
            }
            else if (odt && r.NodeType is System.Xml.XmlNodeType.Text or System.Xml.XmlNodeType.SignificantWhitespace) sb.Append(r.Value);
            else if (r.NodeType == System.Xml.XmlNodeType.EndElement && (odt ? r.LocalName is "p" or "h" : r.LocalName == "p"))
            {
                result.Add(new(sb.ToString(), heading));
                chars += sb.Length;
                sb.Clear();
                heading = false;
            }
        }
        // Sin párrafos vacíos repetidos
        var clean = new List<Paragraph>();
        foreach (var p in result)
            if (p.Text.Trim().Length > 0 || (clean.Count > 0 && clean[^1].Text.Trim().Length > 0)) clean.Add(p);
        return clean.Count > 0 ? clean : null;
    }

    /// <summary>Primeras filas de un .xlsx o .csv (máximo 40 filas y 12 columnas). Null si no se puede leer.</summary>
    public static List<string[]>? ReadTable(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        const int MaxRows = 40, MaxCols = 12;
        if (ext == ".csv")
        {
            var lines = File.ReadLines(path).Take(MaxRows).ToList();
            if (lines.Count == 0) return null;
            char sep = lines[0].Count(c => c == ';') > lines[0].Count(c => c == ',') ? ';' : ',';
            return lines.Select(l => SplitCsv(l, sep).Take(MaxCols).ToArray()).ToList();
        }
        if (ext is not (".xlsx" or ".xlsm" or ".xltx")) return null;

        using var zip = ZipFile.OpenRead(path);
        // Textos compartidos (las celdas de texto guardan solo el número)
        var shared = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is { } ss)
        {
            using var r = System.Xml.XmlReader.Create(ss.Open());
            var sb = new System.Text.StringBuilder();
            while (r.Read())
            {
                if (r.NodeType == System.Xml.XmlNodeType.Element && r.LocalName == "si") sb.Clear();
                else if (r.NodeType == System.Xml.XmlNodeType.Element && r.LocalName == "t" && !r.IsEmptyElement) sb.Append(r.ReadElementContentAsString());
                if (r.NodeType == System.Xml.XmlNodeType.EndElement && r.LocalName == "si") shared.Add(sb.ToString());
            }
        }
        // Qué estilos de celda son fechas u horas (Excel las guarda como números)
        var dateStyles = new List<int>(); // por índice de estilo: 0 = número, 1 = fecha, 2 = hora, 3 = fecha y hora
        if (zip.GetEntry("xl/styles.xml") is { } st)
        {
            var custom = new Dictionary<int, string>();
            using var r = System.Xml.XmlReader.Create(st.Open());
            bool inXfs = false;
            while (r.Read())
            {
                if (r.NodeType == System.Xml.XmlNodeType.Element && r.LocalName == "numFmt"
                    && int.TryParse(r.GetAttribute("numFmtId"), out var fid))
                    custom[fid] = r.GetAttribute("formatCode") ?? "";
                else if (r.NodeType == System.Xml.XmlNodeType.Element && r.LocalName == "cellXfs") inXfs = !r.IsEmptyElement;
                else if (r.NodeType == System.Xml.XmlNodeType.EndElement && r.LocalName == "cellXfs") inXfs = false;
                else if (inXfs && r.NodeType == System.Xml.XmlNodeType.Element && r.LocalName == "xf")
                {
                    int id = int.TryParse(r.GetAttribute("numFmtId"), out var n) ? n : 0;
                    int kind = id switch
                    {
                        >= 14 and <= 17 => 1, 18 or 19 or 20 or 21 or 45 or 46 or 47 => 2, 22 => 3,
                        _ when custom.TryGetValue(id, out var code) => DateKind(code), _ => 0,
                    };
                    dateStyles.Add(kind);
                }
            }
        }

        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml")
                    ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml"));
        if (sheet == null) return null;

        var rows = new SortedDictionary<int, string[]>();
        using (var r = System.Xml.XmlReader.Create(sheet.Open()))
        {
            int rowNum = 0, autoCol = 0;
            while (r.Read())
            {
                if (r.NodeType != System.Xml.XmlNodeType.Element) continue;
                if (r.LocalName == "row")
                {
                    rowNum = int.TryParse(r.GetAttribute("r"), out var rn) ? rn : rowNum + 1;
                    autoCol = 0;
                    if (rowNum > MaxRows) break;
                }
                else if (r.LocalName == "c")
                {
                    var refAttr = r.GetAttribute("r") ?? "";
                    int col = 0;
                    foreach (var ch in refAttr) { if (!char.IsLetter(ch)) break; col = col * 26 + (char.ToUpperInvariant(ch) - 'A' + 1); }
                    col = col > 0 ? col - 1 : autoCol;
                    autoCol = col + 1;
                    var type = r.GetAttribute("t");
                    int style = int.TryParse(r.GetAttribute("s"), out var sIdx) && sIdx < dateStyles.Count ? dateStyles[sIdx] : 0;
                    string value = "";
                    if (!r.IsEmptyElement)
                    {
                        using var cell = r.ReadSubtree();
                        while (cell.Read())
                            if (cell.NodeType == System.Xml.XmlNodeType.Element && cell.LocalName is "v" or "t")
                            { value += cell.ReadElementContentAsString(); }
                    }
                    if (type == "s" && int.TryParse(value, out var si) && si < shared.Count) value = shared[si];
                    else if (type == "b") value = value == "1" ? L.T("TRUE", "VERDADERO") : L.T("FALSE", "FALSO");
                    else if (type is null or "n" && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                    {
                        if (style > 0 && d > -657435 && d < 2958466)
                        {
                            var dt = DateTime.FromOADate(d);
                            value = style switch { 1 => dt.ToString(L.T("yyyy-MM-dd", "dd/MM/yyyy")), 2 => dt.ToString("HH:mm"), _ => dt.ToString(L.T("yyyy-MM-dd HH:mm", "dd/MM/yyyy HH:mm")) };
                        }
                        else value = Math.Round(d, 6).ToString(System.Globalization.CultureInfo.CurrentCulture);
                    }
                    if (col >= MaxCols || rowNum < 1) continue;
                    if (!rows.TryGetValue(rowNum, out var arr)) rows[rowNum] = arr = new string[MaxCols];
                    arr[col] = value;
                }
            }
        }
        if (rows.Count == 0) return null;
        int lastCol = rows.Values.Max(a => Array.FindLastIndex(a, v => !string.IsNullOrEmpty(v))) + 1;
        int lastRow = rows.Keys.Max();
        var result = new List<string[]>();
        for (int i = 1; i <= lastRow; i++)
            result.Add(rows.TryGetValue(i, out var a) ? a.Take(lastCol).Select(v => v ?? "").ToArray() : new string[lastCol].Select(_ => "").ToArray());
        return lastCol > 0 ? result : null;
    }

    /// <summary>Si un formato personalizado de Excel es de fecha (1), hora (2) o ambos (3).</summary>
    static int DateKind(string code)
    {
        // Quitar lo que va entre comillas o corchetes ([Red], "texto") antes de buscar d/m/y/h/s
        var c = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.", "").ToLowerInvariant();
        bool date = c.Contains('d') || c.Contains('y');
        bool time = c.Contains('h') || c.Contains('s');
        if (!date && !time && c.Contains('m')) date = true;
        return date && time ? 3 : date ? 1 : time ? 2 : 0;
    }

    static IEnumerable<string> SplitCsv(string line, char sep)
    {
        var sb = new System.Text.StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else quoted = !quoted; }
            else if (c == sep && !quoted) { yield return sb.ToString(); sb.Clear(); }
            else sb.Append(c);
        }
        yield return sb.ToString();
    }

    // ---------- Miniaturas (Office y modelos 3D) ----------

    /// <summary>
    /// Miniatura del documento: primero la que Office guarda dentro del archivo (docx/xlsx/pptx);
    /// si no hay, la que Windows muestra en el Explorador. Null si no hay ninguna.
    /// </summary>
    public static BitmapSource? LoadThumbnail(string path, int size)
    {
        try { if (FromOfficeZip(path) is { } z) return z; } catch { /* no es un zip válido */ }
        return ShellThumbnail(path, size);
    }

    static BitmapSource? FromOfficeZip(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext.Length < 5 || !(ext.EndsWith('x') || ext.EndsWith('m') || ext is ".odt" or ".ods" or ".odp")) return null;
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("docProps/thumbnail.jpeg") ?? zip.GetEntry("docProps/thumbnail.jpg")
                    ?? zip.GetEntry("docProps/thumbnail.png") ?? zip.GetEntry("Thumbnails/thumbnail.png");
        if (entry == null) return null;
        using var ms = new MemoryStream();
        using (var s = entry.Open()) s.CopyTo(ms);
        ms.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    /// <summary>La miniatura que Windows genera para el Explorador (solo miniatura real, nunca el ícono).</summary>
    public static BitmapSource? ShellThumbnail(string path, int size)
    {
        BitmapSource? result = null;
        // Los generadores de miniaturas de Windows necesitan un hilo STA
        var t = new Thread(() =>
        {
            try
            {
                SHCreateItemFromParsingName(Path.GetFullPath(path), IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
                const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_THUMBNAILONLY = 0x8;
                if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out var hbmp) == 0 && hbmp != IntPtr.Zero)
                {
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHBitmap(hbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        result = src;
                    }
                    finally { DeleteObject(hbmp); }
                }
                Marshal.ReleaseComObject(factory);
            }
            catch { result = null; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        return t.Join(TimeSpan.FromSeconds(15)) ? result : null;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SIZE { public int cx, cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr pbc,
        [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
}
