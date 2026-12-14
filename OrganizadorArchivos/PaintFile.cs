using System.IO.Compression;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace OrganizadorArchivos;

/// <summary>
/// Imagen de los archivos de programas de dibujo:
///   .mdp  (MediBang Paint / FireAlpaca): se juntan las capas
///   .kra  (Krita): es un zip con la imagen final adentro (mergedimage.png)
///   .clip (Clip Studio Paint): trae una base de datos SQLite con la vista previa del lienzo
/// </summary>
public static class PaintFile
{
    public static bool IsPaint(string path) => KindName(path) != null;

    public static string? KindName(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mdp" => L.T("MediBang drawing", "Dibujo de MediBang"),
        ".kra" => L.T("Krita drawing", "Dibujo de Krita"),
        ".clip" => L.T("Clip Studio drawing", "Dibujo de Clip Studio"),
        _ => null,
    };

    /// <summary>Lee la imagen (lanza una excepción si no se puede). maxSide = 0: tamaño original.</summary>
    public static BitmapSource Load(string path, int maxSide)
    {
        var img = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mdp" => LoadMdp(path),
            ".kra" => LoadKra(path, maxSide),
            ".clip" => LoadClip(path, maxSide),
            _ => throw new NotSupportedException(),
        };
        if (maxSide > 0 && Math.Max(img.PixelWidth, img.PixelHeight) > maxSide)
        {
            double s = (double)maxSide / Math.Max(img.PixelWidth, img.PixelHeight);
            img = new TransformedBitmap(img, new ScaleTransform(s, s));
        }
        img = OnWhite(img); // las partes transparentes se ven como hoja blanca (como en el programa de dibujo)
        img.Freeze();
        return img;
    }

    static BitmapSource OnWhite(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < px.Length; i += 4)
        {
            int inv = 255 - px[i + 3];
            if (inv == 0) continue;
            px[i] = (byte)(px[i] + inv); px[i + 1] = (byte)(px[i + 1] + inv); px[i + 2] = (byte)(px[i + 2] + inv);
            px[i + 3] = 255;
        }
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4);
    }

    static BitmapSource Decode(byte[] data, int maxSide)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(data);
        if (maxSide > 0) bmp.DecodePixelWidth = maxSide; // se ajusta después si es más alta que ancha
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // ---------- Krita ----------

    static BitmapSource LoadKra(string path, int maxSide)
    {
        using var zip = new ZipArchive(OpenShared(path), ZipArchiveMode.Read);
        var entry = zip.GetEntry("mergedimage.png") ?? zip.GetEntry("preview.png")
                    ?? throw new InvalidDataException(L.T("The Krita file has no image.", "El archivo de Krita no trae imagen."));
        using var s = entry.Open();
        var ms = new MemoryStream();
        s.CopyTo(ms);
        return Decode(ms.ToArray(), 0);
    }

    // ---------- Clip Studio ----------

    static BitmapSource LoadClip(string path, int maxSide)
    {
        // Formato: "CSFCHUNK" + tamaño + desplazamiento, y luego bloques "CHNK" + tipo (4 letras) + tamaño (8 bytes, big-endian)
        var b = File.ReadAllBytes(path);
        if (Encoding.ASCII.GetString(b, 0, 8) != "CSFCHUNK") throw new InvalidDataException(L.T("Not a Clip Studio file.", "No es un archivo de Clip Studio."));
        long pos = 24;
        while (pos + 16 <= b.Length)
        {
            if (Encoding.ASCII.GetString(b, (int)pos, 4) != "CHNK") break;
            var type = Encoding.ASCII.GetString(b, (int)pos + 4, 4);
            long size = 0;
            for (int i = 0; i < 8; i++) size = (size << 8) | b[pos + 8 + i];
            long data = pos + 16;
            if (type == "SQLi")
            {
                var tmp = Path.Combine(Path.GetTempPath(), "oa-clip-" + Guid.NewGuid().ToString("N") + ".sqlite");
                try
                {
                    using (var f = File.Create(tmp)) f.Write(b, (int)data, (int)Math.Min(size, b.Length - data));
                    using var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={tmp};Mode=ReadOnly;Pooling=False");
                    con.Open();
                    using var cmd = con.CreateCommand();
                    cmd.CommandText = "SELECT ImageData FROM CanvasPreview LIMIT 1";
                    if (cmd.ExecuteScalar() is byte[] png) return Decode(png, 0);
                    throw new InvalidDataException(L.T("The Clip Studio file has no preview.", "El archivo de Clip Studio no trae vista previa."));
                }
                finally { try { File.Delete(tmp); } catch { } }
            }
            pos = data + size;
        }
        throw new InvalidDataException(L.T("The Clip Studio file has no preview.", "El archivo de Clip Studio no trae vista previa."));
    }

    // ---------- MediBang / FireAlpaca ----------

    record Block(int Offset, int Length, bool Compressed);

    static BitmapSource LoadMdp(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length < 20 || Encoding.ASCII.GetString(b, 0, 7) != "mdipack") throw new InvalidDataException(L.T("Not a MediBang file.", "No es un archivo de MediBang."));
        int xmlLen = BitConverter.ToInt32(b, 12);
        var xml = XDocument.Parse(Encoding.UTF8.GetString(b, 20, xmlLen)).Root!;

        // Bloques binarios: "PAC " + tamaño total + tipo (1 = comprimido) + tamaño de datos + ... + nombre (en +0x44)
        var blocks = new Dictionary<string, Block>();
        for (int pos = 20 + xmlLen; pos + 0x84 <= b.Length;)
        {
            if (b[pos] != 'P' || b[pos + 1] != 'A' || b[pos + 2] != 'C' || b[pos + 3] != ' ') break;
            int total = BitConverter.ToInt32(b, pos + 4);
            int kind = BitConverter.ToInt32(b, pos + 8);
            int dataLen = BitConverter.ToInt32(b, pos + 12);
            int nameEnd = Array.IndexOf(b, (byte)0, pos + 0x44, 64);
            var name = Encoding.ASCII.GetString(b, pos + 0x44, (nameEnd < 0 ? pos + 0x44 + 64 : nameEnd) - (pos + 0x44));
            if (total <= 0) break;
            blocks[name] = new Block(pos + total - dataLen, dataLen, kind == 1);
            pos += total;
        }

        int w = Int(xml, "width"), h = Int(xml, "height");
        try { return CompositeMdp(b, xml, blocks, w, h); }
        catch
        {
            // Si algo falla con las capas, se usa la miniatura que guarda MediBang
            var th = xml.Element("Thumb") ?? throw new InvalidDataException(L.T("No thumbnail.", "Sin miniatura."));
            var raw = Read(b, blocks[(string?)th.Attribute("bin") ?? "thumb"]);
            int tw = Int(th, "width"), tH = Int(th, "height");
            return BitmapSource.Create(tw, tH, 96, 96, PixelFormats.Bgra32, null, raw, tw * 4);
        }
    }

    static int Int(XElement e, string name) => int.TryParse((string?)e.Attribute(name), out var v) ? v : 0;

    static byte[] Read(byte[] b, Block blk)
    {
        if (!blk.Compressed) return b.AsSpan(blk.Offset, blk.Length).ToArray();
        using var z = new ZLibStream(new MemoryStream(b, blk.Offset, blk.Length), CompressionMode.Decompress);
        var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    static BitmapSource CompositeMdp(byte[] b, XElement xml, Dictionary<string, Block> blocks, int w, int h)
    {
        if (w <= 0 || h <= 0 || (long)w * h > 120_000_000) throw new InvalidDataException(L.T("Invalid size.", "Tamaño no válido."));
        var canvas = new byte[w * h * 4];   // BGRA premultiplicado
        var baseAlpha = new byte[w * h];    // alfa de la última capa normal (para las capas "recortadas")

        var layers = xml.Element("Layers")?.Elements("Layer").ToList() ?? new();
        var byId = layers.Where(l => l.Attribute("id") != null).GroupBy(l => Int(l, "id")).ToDictionary(g => g.Key, g => g.First());

        bool Visible(XElement l)
        {
            for (int guard = 0; l != null && guard < 64; guard++)
            {
                if ((string?)l.Attribute("visible") == "false") return false;
                int parent = Int(l, "parentId");
                if (l.Attribute("parentId") == null || parent < 0 || !byId.TryGetValue(parent, out var p)) break;
                l = p;
            }
            return true;
        }

        // La lista del XML va de abajo hacia arriba
        foreach (var layer in layers)
        {
            var bin = (string?)layer.Attribute("bin");
            if (bin == null || !blocks.TryGetValue(bin, out var blk)) continue; // carpetas de capas
            bool visible = Visible(layer);
            bool clipping = (string?)layer.Attribute("clipping") == "true";
            if (!visible) { if (!clipping) Array.Clear(baseAlpha); continue; }

            int ox = Int(layer, "ofsx"), oy = Int(layer, "ofsy");
            int lw = Int(layer, "width"), lh = Int(layer, "height");
            int alpha = layer.Attribute("alpha") == null ? 255 : Int(layer, "alpha");
            var mode = (string?)layer.Attribute("mode") ?? "normal";
            bool is8 = ((string?)layer.Attribute("type") ?? "").StartsWith("8");
            if (!clipping) Array.Clear(baseAlpha);

            var data = Read(b, blk);
            if (data.Length < 8) continue; // capa vacía (solo trae "0 cuadros")
            int nTiles = BitConverter.ToInt32(data, 0), ts = BitConverter.ToInt32(data, 4);
            if (ts <= 0 || ts > 4096) continue;
            int p = 8;
            for (int t = 0; t < nTiles && p + 16 <= data.Length; t++)
            {
                int col = BitConverter.ToInt32(data, p), row = BitConverter.ToInt32(data, p + 4);
                int size = BitConverter.ToInt32(data, p + 12);
                byte[] px;
                using (var z = new ZLibStream(new MemoryStream(data, p + 16, size), CompressionMode.Decompress))
                {
                    var ms = new MemoryStream();
                    z.CopyTo(ms);
                    px = ms.ToArray();
                }
                p += 16 + ((size + 3) & ~3);

                int bpp = is8 || px.Length == ts * ts ? 1 : 4;
                for (int ty = 0; ty < ts; ty++)
                {
                    int ly = row * ts + ty;
                    int cy = oy + ly;
                    if (ly >= lh || cy < 0 || cy >= h) continue;
                    for (int tx = 0; tx < ts; tx++)
                    {
                        int lx = col * ts + tx;
                        int cx = ox + lx;
                        if (lx >= lw || cx < 0 || cx >= w) continue;
                        int si = (ty * ts + tx) * bpp;
                        if (si + bpp > px.Length) continue;
                        int sb, sg, sr, sa;
                        if (bpp == 4) { sb = px[si]; sg = px[si + 1]; sr = px[si + 2]; sa = px[si + 3]; }
                        else { sb = sg = sr = 0; sa = px[si]; }
                        int ci = cy * w + cx;
                        if (!clipping) baseAlpha[ci] = (byte)sa;
                        sa = sa * alpha / 255;
                        if (clipping) sa = sa * baseAlpha[ci] / 255;
                        if (sa == 0) continue;
                        Blend(canvas, ci * 4, sr, sg, sb, sa, mode);
                    }
                }
            }
        }

        // Fondo de color si el dibujo no usa fondo transparente
        if ((string?)xml.Attribute("checkerBG") != "true")
        {
            int br = Int(xml, "bgColorR"), bg = Int(xml, "bgColorG"), bb = Int(xml, "bgColorB");
            for (int i = 0; i < canvas.Length; i += 4)
            {
                int inv = 255 - canvas[i + 3];
                canvas[i] = (byte)(canvas[i] + bb * inv / 255);
                canvas[i + 1] = (byte)(canvas[i + 1] + bg * inv / 255);
                canvas[i + 2] = (byte)(canvas[i + 2] + br * inv / 255);
                canvas[i + 3] = 255;
            }
        }
        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, canvas, w * 4);
    }

    /// <summary>Mezcla un píxel (color normal, alfa 0-255) sobre el lienzo premultiplicado.</summary>
    static void Blend(byte[] c, int i, int sr, int sg, int sb, int sa, string mode)
    {
        int da = c[i + 3];
        int Mix(int d, int s) // d: destino premultiplicado; s: color de la capa
        {
            if (mode == "normal" || da == 0) return (s * sa + d * (255 - sa)) / 255;
            int cb = d * 255 / da; // color del destino sin premultiplicar
            int blended = mode switch
            {
                "mul" or "multiply" => cb * s / 255,
                "screen" => 255 - (255 - cb) * (255 - s) / 255,
                "add" or "linearDodge" => Math.Min(255, cb + s),
                "overlay" => cb < 128 ? 2 * cb * s / 255 : 255 - 2 * (255 - cb) * (255 - s) / 255,
                "darken" => Math.Min(cb, s),
                "lighten" => Math.Max(cb, s),
                _ => s,
            };
            // Co = a·(1−Da)·s + a·Da·B + (1−a)·D
            return (sa * (255 - da) / 255 * s + sa * da / 255 * blended + (255 - sa) * d) / 255;
        }
        int nb = Mix(c[i], sb), ng = Mix(c[i + 1], sg), nr = Mix(c[i + 2], sr);
        int na = sa + da * (255 - sa) / 255;
        c[i] = (byte)Math.Min(nb, na); c[i + 1] = (byte)Math.Min(ng, na); c[i + 2] = (byte)Math.Min(nr, na);
        c[i + 3] = (byte)na;
    }
}
