using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace OrganizadorArchivos;

/// <summary>
/// Caché de vistas previas ya generadas (fotos reducidas, dibujos, páginas de PDF, miniaturas de documentos).
/// Se guarda en la carpeta «cache» junto al programa (nunca dentro de la carpeta de archivos del usuario).
/// Si ahí no se puede escribir, se usa AppData. Las últimas también quedan en memoria.
/// La clave incluye tamaño y fecha del archivo: si el archivo cambia, se genera de nuevo.
/// </summary>
public static class PreviewCache
{
    /// <summary>Carpeta raíz de las cachés de la app.</summary>
    public static readonly string Root = ResolveRoot();

    const long MaxDiskBytes = 500L * 1024 * 1024; // al pasarse se borran las más viejas
    const int MemoryItems = 40;

    static readonly object gate = new();
    static readonly LinkedList<(string Key, BitmapSource Image)> lru = new();
    static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> index = new();

    static string ResolveRoot()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "cache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrganizadorArchivos", "cache"),
        };
        foreach (var dir in candidates)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var probe = Path.Combine(dir, ".prueba-escritura");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return dir;
            }
            catch { /* sin permiso: probar la siguiente */ }
        }
        return Path.Combine(Path.GetTempPath(), "databaul-cache");
    }

    /// <summary>Subcarpeta de la caché (se crea si no existe).</summary>
    public static string Dir(string name)
    {
        var d = Path.Combine(Root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    static string Images => Dir("vistas");

    /// <summary>Clave del archivo en su estado actual (null si no existe).</summary>
    public static string? Key(string path, int width, string extra = "")
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
                $"v1|{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{width}|{extra}")));
        }
        catch { return null; }
    }

    /// <summary>La vista guardada, o null si no hay.</summary>
    public static BitmapSource? Get(string? key)
    {
        if (key == null) return null;
        lock (gate)
        {
            if (index.TryGetValue(key, out var node))
            {
                lru.Remove(node);
                lru.AddFirst(node);
                return node.Value.Image;
            }
        }
        var file = Path.Combine(Images, key + ".png");
        if (!File.Exists(file)) return null;
        try
        {
            BitmapImage bmp;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = fs;
                bmp.EndInit();
                bmp.Freeze();
            }
            try { File.SetLastWriteTimeUtc(file, DateTime.UtcNow); } catch { } // usada hace poco: no se borra primero
            Remember(key, bmp);
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Guarda la vista (en memoria ya, en disco en segundo plano).</summary>
    public static void Put(string? key, BitmapSource? image)
    {
        if (key == null || image == null) return;
        if (!image.IsFrozen)
        {
            if (!image.CanFreeze) return;
            image.Freeze();
        }
        Remember(key, image);
        Task.Run(() =>
        {
            var file = Path.Combine(Images, key + ".png");
            if (File.Exists(file)) return;
            var tmp = file + "." + Environment.CurrentManagedThreadId + ".tmp";
            try
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(image));
                using (var fs = File.Create(tmp)) enc.Save(fs);
                File.Move(tmp, file, overwrite: true);
            }
            catch { try { File.Delete(tmp); } catch { } }
        });
    }

    static void Remember(string key, BitmapSource image)
    {
        lock (gate)
        {
            if (index.TryGetValue(key, out var old)) lru.Remove(old);
            index[key] = lru.AddFirst((key, image));
            while (lru.Count > MemoryItems)
            {
                index.Remove(lru.Last!.Value.Key);
                lru.RemoveLast();
            }
        }
    }

    /// <summary>Al abrir la app: mueve la caché vieja de AppData y borra lo más viejo si pasa del límite.</summary>
    public static void Maintain() => Task.Run(() =>
    {
        try { MoveOldMeshCache(); } catch { }
        try { Trim(); } catch { }
    });

    /// <summary>Las mallas 3D se guardaban en AppData; ahora van junto al programa.</summary>
    static void MoveOldMeshCache()
    {
        var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OrganizadorArchivos", "mallas");
        var dest = Path.Combine(Root, "mallas");
        if (!Directory.Exists(old) || string.Equals(Path.GetFullPath(old), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) return;
        if (!Directory.Exists(dest) && string.Equals(Path.GetPathRoot(old), Path.GetPathRoot(dest), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(old, dest);
            return;
        }
        foreach (var f in Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(dest, Path.GetRelativePath(old, f));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target)) File.Copy(f, target);
        }
        Directory.Delete(old, true);
    }

    static void Trim()
    {
        var dir = new DirectoryInfo(Images);
        var files = dir.GetFiles("*", SearchOption.TopDirectoryOnly);
        foreach (var f in files.Where(f => f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            try { f.Delete(); } catch { }
        var pngs = files.Where(f => f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f.LastWriteTimeUtc).ToList();
        long total = pngs.Sum(f => f.Length);
        if (total <= MaxDiskBytes) return;
        foreach (var f in pngs)
        {
            if (total <= MaxDiskBytes * 8 / 10) break;
            try { f.Delete(); total -= f.Length; } catch { }
        }
    }
}
