using System.Numerics;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OrganizadorArchivos;

/// <summary>Un grupo de archivos repetidos (exactos) o parecidos (imágenes).</summary>
public class DupGroup
{
    public bool Exact { get; init; }
    /// <summary>Parecido mínimo dentro del grupo, en % (100 en los exactos).</summary>
    public int Similarity { get; init; }
    public List<FileEntry> Files { get; init; } = new();
}

/// <summary>
/// Detección de duplicados:
///  - Exactos: SHA-256 del contenido. Solo se lee completo un archivo si hay otro del mismo tamaño
///    (dos archivos de distinto tamaño nunca son iguales).
///  - Parecidos: hash perceptual (dHash de 64 bits) de las imágenes; se comparan los bits distintos.
/// Las carpetas no se comparan. Nunca se borra nada aquí.
/// </summary>
public static class DupFinder
{
    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif", ".ico" };

    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path));

    /// <summary>Bits distintos permitidos según el nivel (0 estricto, 1 normal, 2 amplio).</summary>
    public static int MaxDistance(int level) => level switch { 0 => 3, 2 => 10, _ => 6 };

    /// <summary>Copia de lo que se sabe de un archivo (tomada en el hilo de la ventana).</summary>
    public record ScanItem(FileEntry Entry, string Path, string? Hash, ulong? PHash, long Size, long Time);

    /// <summary>Hashes nuevos de un archivo, para guardar en su entrada (en el hilo de la ventana).</summary>
    public record ScanResult(FileEntry Entry, string? Hash, ulong? PHash, long Size, long Time);

    public record ScanReport(int Done, int Total, List<ScanResult> Batch);

    // ---------- Pausa mientras se ven archivos ----------
    // El análisis lee el disco; si a la vez se abre una vista previa, las dos cosas van lentas.
    // Mientras haya algo cargando (o hasta un rato después de elegir un archivo) el análisis espera.

    static long pauseUntil;
    static int holds;

    /// <summary>Detiene el análisis durante este tiempo (se alarga si se vuelve a llamar).</summary>
    public static void PauseFor(int ms)
    {
        long until = Environment.TickCount64 + ms;
        long cur;
        while ((cur = Interlocked.Read(ref pauseUntil)) < until && Interlocked.CompareExchange(ref pauseUntil, until, cur) != cur) { }
    }

    /// <summary>Detiene el análisis hasta que se libere lo devuelto (y un momento más).</summary>
    public static IDisposable Hold()
    {
        Interlocked.Increment(ref holds);
        return new Holder();
    }

    sealed class Holder : IDisposable
    {
        int done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) != 0) return;
            PauseFor(1500);
            Interlocked.Decrement(ref holds);
        }
    }

    static void WaitWhilePaused(CancellationToken ct)
    {
        while (Volatile.Read(ref holds) > 0 || Environment.TickCount64 < Interlocked.Read(ref pauseUntil))
        {
            ct.ThrowIfCancellationRequested();
            Thread.Sleep(100);
        }
    }

    /// <summary>
    /// Calcula lo que falta o quedó viejo (el archivo cambió de tamaño o de fecha).
    /// Va mandando los resultados por partes, para guardarlos aunque se cierre la app a la mitad.
    /// </summary>
    public static void Scan(List<ScanItem> items, IProgress<ScanReport> progress, CancellationToken ct)
    {
        // 1) Tamaño y fecha actuales de cada archivo (rápido: no se lee el contenido)
        var stats = new List<(ScanItem Item, long Size, long Time)>(items.Count);
        foreach (var it in items)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(it.Path);
                if (fi.Exists) stats.Add((it, fi.Length, fi.LastWriteTimeUtc.Ticks));
            }
            catch { /* sin acceso: se omite */ }
        }

        // 2) Qué hay que calcular
        var sizeCount = stats.GroupBy(s => s.Size).ToDictionary(g => g.Key, g => g.Count());
        var work = new List<(ScanItem Item, long Size, long Time, bool Stale, bool NeedSha)>();
        foreach (var (it, size, time) in stats)
        {
            bool stale = it.Size != size || it.Time != time;
            bool needSha = size > 0 && sizeCount[size] > 1 && (stale || it.Hash == null);
            if (stale || needSha) work.Add((it, size, time, stale, needSha));
        }
        if (work.Count == 0) { progress.Report(new ScanReport(0, 0, new())); return; }

        // 3) Calcular (de a uno: los discos externos rinden mejor así)
        var batch = new List<ScanResult>();
        var lastFlush = Environment.TickCount64;
        for (int i = 0; i < work.Count; i++)
        {
            WaitWhilePaused(ct);
            var w = work[i];
            string? hash = w.Stale ? null : w.Item.Hash;
            ulong? phash = w.Stale ? null : w.Item.PHash;
            try
            {
                if (w.NeedSha) hash = Sha256(w.Item.Path, ct);
                if (w.Stale && IsImage(w.Item.Path)) phash = DHash(w.Item.Path);
                batch.Add(new ScanResult(w.Item.Entry, hash, phash, w.Size, w.Time));
            }
            catch (OperationCanceledException) { throw; }
            catch { /* en uso o dañado: se reintentará la próxima vez */ }

            bool last = i == work.Count - 1;
            if (last || batch.Count >= 200 || Environment.TickCount64 - lastFlush > 1500)
            {
                progress.Report(new ScanReport(i + 1, work.Count, batch));
                batch = new List<ScanResult>();
                lastFlush = Environment.TickCount64;
            }
        }
    }

    static string Sha256(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var sha = SHA256.Create();
        var buf = new byte[1 << 20];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            WaitWhilePaused(ct); // archivos grandes: también se pausa a la mitad
            sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    /// <summary>
    /// dHash: la imagen reducida a 9×8 en gris; cada bit dice si un punto es más claro que el de su derecha.
    /// No cambia al redimensionar o recomprimir la foto. Null si no se puede leer.
    /// </summary>
    public static ulong? DHash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 9;
            bmp.DecodePixelHeight = 8;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();

            var gray = new FormatConvertedBitmap(bmp, PixelFormats.Gray8, null, 0);
            if (gray.PixelWidth != 9 || gray.PixelHeight != 8)
            {
                // Algunos formatos no respetan el tamaño pedido: se escala a mano
                var scaled = new TransformedBitmap(gray, new ScaleTransform(9.0 / gray.PixelWidth, 8.0 / gray.PixelHeight));
                gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
            }
            var px = new byte[9 * 8];
            gray.CopyPixels(px, 9, 0);

            ulong h = 0;
            int bit = 0;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++, bit++)
                    if (px[y * 9 + x] > px[y * 9 + x + 1]) h |= 1UL << bit;
            return h;
        }
        catch { return null; }
    }

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    public static int SimilarityPercent(int distance) => (int)Math.Round(100.0 * (64 - distance) / 64);

    /// <summary>
    /// Arma los grupos. Las imágenes parecidas se juntan en «posible duplicado» (y si entre ellas hay
    /// copias exactas, van en ese mismo grupo). Las demás copias exactas forman su propio grupo.
    /// </summary>
    public static List<DupGroup> FindGroups(IEnumerable<FileEntry> files, int maxDistance, IEnumerable<string>? ignored = null)
    {
        var list = files.ToList();
        var skip = ignored == null ? new HashSet<string>() : new HashSet<string>(ignored);
        var index = new Dictionary<FileEntry, int>();
        for (int i = 0; i < list.Count; i++) index[list[i]] = i;
        var parent = Enumerable.Range(0, list.Count).ToArray();
        int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Link(FileEntry a, FileEntry b)
        {
            if (skip.Count > 0 && skip.Contains(PairKey(a.Id, b.Id))) return; // el usuario dijo que no son duplicados
            parent[Find(index[a])] = Find(index[b]);
        }

        // Copias exactas: mismo SHA-256
        foreach (var g in list.Where(f => f.Hash != null).GroupBy(f => f.Hash))
        {
            var same = g.ToList();
            for (int a = 0; a < same.Count; a++)
                for (int b = a + 1; b < same.Count; b++)
                    Link(same[a], same[b]);
        }

        // Imágenes parecidas: pocos bits distintos en el hash perceptual
        var img = list.Where(f => f.PHash != null).ToArray();
        for (int a = 0; a < img.Length; a++)
            for (int b = a + 1; b < img.Length; b++)
                if (Distance(img[a].PHash!.Value, img[b].PHash!.Value) <= maxDistance)
                    Link(img[a], img[b]);

        var groups = new List<DupGroup>();
        foreach (var comp in list.GroupBy(f => Find(index[f])).Where(c => c.Count() > 1))
        {
            var fs = comp.ToList();
            bool exact = fs[0].Hash != null && fs.All(f => f.Hash == fs[0].Hash);
            int worst = 0;
            var p = fs.Where(f => f.PHash != null).Select(f => f.PHash!.Value).ToList();
            if (!exact && p.Count > 1) worst = p.Max(x => Distance(p[0], x));
            groups.Add(new DupGroup { Exact = exact, Similarity = exact ? 100 : SimilarityPercent(worst), Files = fs });
        }

        // Primero los exactos y, dentro de cada tipo, los que más espacio liberan
        return groups.OrderByDescending(g => g.Exact)
                     .ThenByDescending(g => g.Files.Sum(f => f.HashSize) - g.Files.Max(f => f.HashSize))
                     .ToList();
    }

    /// <summary>Clave de un par de archivos (el orden no importa).</summary>
    public static string PairKey(string a, string b) => string.CompareOrdinal(a, b) < 0 ? $"{a}|{b}" : $"{b}|{a}";
}