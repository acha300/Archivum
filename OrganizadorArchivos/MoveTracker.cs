namespace OrganizadorArchivos;

/// <summary>
/// Reconoce archivos y carpetas que se movieron o renombraron desde el Explorador, para que conserven
/// sus etiquetas, su nota y lo demás. Compara lo que desapareció con lo que apareció.
/// Ante la duda no empareja: es peor poner etiquetas ajenas que no ponerlas.
/// </summary>
public static class MoveTracker
{
    /// <summary>Un archivo que está en el disco y la biblioteca todavía no conoce.</summary>
    public record Found(string Year, string Path, long Size, long Modified, long Created);

    /// <summary>Empareja archivos desaparecidos con archivos nuevos. Cada uno se usa una sola vez.</summary>
    public static List<(FileEntry Old, Found New)> MatchFiles(IEnumerable<FileEntry> lost, IEnumerable<Found> found)
    {
        var olds = lost.Where(f => f.DiskTime != 0).ToList(); // sin firma guardada no hay con qué comparar
        var news = found.ToList();
        var result = new List<(FileEntry, Found)>();

        void Take(FileEntry o, Found n)
        {
            result.Add((o, n));
            olds.Remove(o);
            news.Remove(n);
        }

        // 1) Movido: mismo nombre, tamaño y fecha. Si hay varios iguales, primero los que más carpetas comparten
        var bySignature = news.ToLookup(n => (n.Size, n.Modified, Name(n.Path)));
        var pairs = olds.SelectMany(o => bySignature[(o.DiskSize, o.DiskTime, Name(o.FileName))]
                .Select(n => (Old: o, New: n, Score: CommonTail(o.FileName, n.Path))))
            .OrderByDescending(p => p.Score).ThenBy(p => p.Old.MissingSince.HasValue).ToList();
        var usedOld = new HashSet<FileEntry>();
        var usedNew = new HashSet<Found>();
        foreach (var p in pairs)
            if (!usedOld.Contains(p.Old) && !usedNew.Contains(p.New))
            {
                usedOld.Add(p.Old);
                usedNew.Add(p.New);
                Take(p.Old, p.New);
            }

        // 2) Renombrado: mismo tamaño y fecha, y no hay otro candidato posible
        foreach (var (o, n) in UniquePairs(olds, o => o.DiskSize > 0 ? (o.DiskSize, o.DiskTime, Ext(o.FileName)) : null,
                                           news, n => n.Size > 0 ? (n.Size, n.Modified, Ext(n.Path)) : null))
            Take(o, n);

        // 3) Editado y luego movido: cambió el contenido, pero conserva el nombre y la fecha de creación
        foreach (var (o, n) in UniquePairs(olds, o => o.DiskCreated != 0 ? (o.DiskCreated, 0L, Name(o.FileName)) : null,
                                           news, n => (n.Created, 0L, Name(n.Path))))
            Take(o, n);
        return result;
    }

    /// <summary>
    /// Empareja carpetas desaparecidas con carpetas nuevas: por su fecha de creación (Windows la conserva al mover
    /// o renombrar) o, si no, porque sus archivos se fueron todos juntos a otra carpeta.
    /// </summary>
    public static List<(FolderEntry Old, string Year, string Path)> MatchFolders(IEnumerable<FolderEntry> lost,
        IEnumerable<(string Year, string Path, long Created)> found,
        IReadOnlyCollection<(string OldYear, string OldPath, string NewYear, string NewPath)> movedFiles)
    {
        var olds = lost.ToList();
        var news = found.ToList();
        var result = new List<(FolderEntry, string, string)>();
        foreach (var (o, n) in UniquePairs(olds, o => o.DiskCreated != 0 ? (o.DiskCreated, 0L, "") : null, news, n => (n.Created, 0L, "")))
        {
            result.Add((o, n.Year, n.Path));
            olds.Remove(o);
            news.Remove(n);
        }

        foreach (var o in olds)
        {
            var targets = new HashSet<(string, string)>();
            foreach (var m in movedFiles.Where(m => m.OldYear == o.Year && LibraryService.IsUnder(m.OldPath, o.Path)))
            {
                var tail = m.OldPath.Substring(o.Path.Length); // "\sub\foto.jpg"
                targets.Add(m.NewPath.Length > tail.Length && m.NewPath.EndsWith(tail, StringComparison.OrdinalIgnoreCase)
                    ? (m.NewYear, m.NewPath[..^tail.Length].ToLowerInvariant()) : ("", ""));
            }
            if (targets.Count != 1) continue;
            var (year, path) = targets.First();
            int i = news.FindIndex(n => n.Year == year && n.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (i < 0) continue;
            result.Add((o, news[i].Year, news[i].Path));
            news.RemoveAt(i);
        }
        return result;
    }

    static string Name(string path) => Path.GetFileName(path).ToLowerInvariant();
    static string Ext(string path) => Path.GetExtension(path).ToLowerInvariant();

    /// <summary>Cuántas partes finales de la ruta coinciden ("a\viaje\1.jpg" y "b\viaje\1.jpg" → 2).</summary>
    static int CommonTail(string a, string b)
    {
        var x = a.Split(Path.DirectorySeparatorChar);
        var y = b.Split(Path.DirectorySeparatorChar);
        int n = 0;
        while (n < x.Length && n < y.Length && x[^(n + 1)].Equals(y[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    /// <summary>Pares cuya clave aparece exactamente una vez en cada lado.</summary>
    static List<(A, B)> UniquePairs<A, B>(IEnumerable<A> left, Func<A, (long, long, string)?> leftKey,
        IEnumerable<B> right, Func<B, (long, long, string)?> rightKey)
    {
        var r = right.Where(b => rightKey(b) != null).GroupBy(b => rightKey(b)!.Value).ToDictionary(g => g.Key, g => g.ToList());
        return left.Where(a => leftKey(a) != null).GroupBy(a => leftKey(a)!.Value)
            .Where(g => g.Count() == 1 && r.TryGetValue(g.Key, out var m) && m.Count == 1)
            .Select(g => (g.First(), r[g.Key][0])).ToList();
    }
}
