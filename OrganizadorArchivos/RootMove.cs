using System.Security.Cryptography;
using System.Text.Json;

namespace OrganizadorArchivos;

/// <summary>Estado de un archivo dentro del traslado.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum MoveState { Pendiente, Copiado, Verificado, Eliminado, Error }

public class MoveEntry
{
    /// <summary>Ruta relativa a la raíz (p. ej. "2026\Viaje\foto.jpg").</summary>
    public string Path { get; set; } = "";
    public long Size { get; set; }
    /// <summary>Fecha de modificación del origen (si cambia, se vuelve a copiar).</summary>
    public long Time { get; set; }
    /// <summary>SHA-256 del origen, calculado al copiar.</summary>
    public string? Hash { get; set; }
    public MoveState State { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Registro del traslado («journal»). Se guarda en el destino y permite retomar si se cancela,
/// se cierra la app o se corta la luz a la mitad.
/// </summary>
public class MoveJournal
{
    public const string FileName = ".databaul-traslado.json";

    public string Source { get; set; } = "";
    public string Dest { get; set; } = "";
    /// <summary>true = mover (al final se borra el origen); false = copiar (el origen se conserva).</summary>
    public bool Move { get; set; } = true;
    public DateTime StartedAt { get; set; } = DateTime.Now;
    /// <summary>Copiando → Verificado (ya se usa el destino) → Terminado.</summary>
    public string Phase { get; set; } = PhaseCopying;
    public List<string> Dirs { get; set; } = new();
    public List<MoveEntry> Files { get; set; } = new();

    public const string PhaseCopying = "Copiando";
    public const string PhaseVerified = "Verificado";
    public const string PhaseDone = "Terminado";

    public static string PathIn(string destRoot) => System.IO.Path.Combine(destRoot, FileName);

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public void Save()
    {
        var path = PathIn(Dest);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, path, overwrite: true);
    }

    public static MoveJournal? Load(string destRoot)
    {
        try
        {
            var path = PathIn(destRoot);
            return File.Exists(path) ? JsonSerializer.Deserialize<MoveJournal>(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }

    public long TotalBytes => Files.Sum(f => f.Size);
    public int VerifiedCount => Files.Count(f => f.State is MoveState.Verificado or MoveState.Eliminado);
    public long VerifiedBytes => Files.Where(f => f.State is MoveState.Verificado or MoveState.Eliminado).Sum(f => f.Size);
    public bool AllVerified => Files.All(f => f.State is MoveState.Verificado or MoveState.Eliminado);
}

/// <summary>
/// Mueve o copia la carpeta principal (Archivum) a otro lugar, archivo por archivo:
/// copia → verifica (tamaño + SHA-256 contra el origen) → y solo al final, como paso aparte,
/// borra el origen. Un archivo con problemas no detiene el resto: queda en la lista de errores.
/// </summary>
public static class RootMover
{
    /// <summary>Sufijo de las copias a medio hacer (la app ignora los .tmp, así que nunca se ven).</summary>
    internal const string PartSuffix = ".dbtraslado.tmp";

    /// <summary>Todo, incluidos ocultos (menos el propio registro y las copias a medias).</summary>
    static readonly EnumerationOptions Everything = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
    };

    /// <summary>La carpeta Archivum que se usará en el destino elegido (igual que al elegir la carpeta principal).</summary>
    public static string DestRootFor(string chosen)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
        if (LibraryService.IsProjectFolder(trimmed) || File.Exists(MoveJournal.PathIn(trimmed))) return trimmed;
        // Un traslado a medias hacia la carpeta con el nombre anterior se retoma ahí mismo
        var legacy = Path.Combine(trimmed, LibraryService.LegacyFolderName);
        return File.Exists(MoveJournal.PathIn(legacy)) ? legacy : Path.Combine(trimmed, LibraryService.ProjectFolderName);
    }

    /// <summary>¿Tiene sentido ofrecer la carpeta elegida tal cual como destino? Solo si está vacía (no se mezcla con otras cosas).</summary>
    public static bool CanUseAsDest(string chosen)
    {
        try
        {
            return !LibraryService.IsProjectFolder(Path.TrimEndingDirectorySeparator(chosen)) && LibraryService.CanUseDirectly(chosen)
                && !Directory.EnumerateFileSystemEntries(chosen).Any();
        }
        catch { return false; }
    }

    static bool SameOrInside(string a, string b)
    {
        a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a));
        b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b));
        return a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || a.StartsWith(b + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lo que se muestra antes de empezar.</summary>
    public record Check(string? Problem, int Files, long Bytes, long BytesToCopy, long FreeBytes, long NeededBytes,
        TimeSpan Estimate, MoveJournal? Existing);

    /// <summary>
    /// Revisa el destino (que exista la unidad, se pueda escribir y haya espacio con margen) y cuenta
    /// archivos y tamaño. Si en el destino hay un traslado a medias desde el mismo origen, se retoma.
    /// </summary>
    public static Check Prepare(string source, string destRoot)
    {
        if (!Directory.Exists(source))
            return new Check(L.T("The current main folder cannot be found (is the disk disconnected?).", "No se encuentra la carpeta principal actual (¿el disco está desconectado?)."), 0, 0, 0, 0, 0, default, null);
        if (SameOrInside(destRoot, source))
            return new Check(L.T("The destination cannot be the main folder itself or be inside it.", "El destino no puede ser la misma carpeta principal ni estar dentro de ella."), 0, 0, 0, 0, 0, default, null);
        if (SameOrInside(source, destRoot))
            return new Check(L.T("The destination cannot contain the current main folder.", "El destino no puede contener a la carpeta principal actual."), 0, 0, 0, 0, 0, default, null);

        var driveRoot = Path.GetPathRoot(destRoot);
        if (string.IsNullOrEmpty(driveRoot) || !Directory.Exists(driveRoot))
            return new Check(L.T("The destination drive does not exist or is not connected.", "La unidad de destino no existe o no está conectada."), 0, 0, 0, 0, 0, default, null);

        var existing = MoveJournal.Load(destRoot);
        if (existing != null && !existing.Source.Equals(Path.TrimEndingDirectorySeparator(source), StringComparison.OrdinalIgnoreCase))
            return new Check(L.T("The destination has an unfinished transfer from another folder.", "En el destino hay un traslado a medias desde otra carpeta."), 0, 0, 0, 0, 0, default, null);
        if (existing == null && Directory.Exists(destRoot) && Directory.EnumerateFileSystemEntries(destRoot).Any())
            return new Check(L.T($"The destination folder “{Path.GetFileName(destRoot)}” already has files. Choose another location.", $"La carpeta de destino «{Path.GetFileName(destRoot)}» ya tiene archivos. Elige otra ubicación."),
                0, 0, 0, 0, 0, default, null);

        // Permiso de escritura: crear y borrar un archivo de prueba
        try
        {
            Directory.CreateDirectory(destRoot);
            var probe = Path.Combine(destRoot, ".prueba-escritura" + PartSuffix);
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            return new Check(L.T($"Cannot write to the destination: {ex.Explain()}", $"No se puede escribir en el destino: {ex.Explain()}"), 0, 0, 0, 0, 0, default, existing);
        }

        var files = Directory.EnumerateFiles(source, "*", Everything).Where(f => !IsOurs(f))
            .Select(f => new FileInfo(f)).ToList();
        long bytes = files.Sum(f => f.Length);
        var done = existing?.Files.Where(f => f.State is MoveState.Verificado or MoveState.Copiado)
                       .ToDictionary(f => f.Path, f => f.Size, StringComparer.OrdinalIgnoreCase)
                   ?? new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long toCopy = files.Sum(f => done.TryGetValue(Path.GetRelativePath(source, f.FullName), out var s) && s == f.Length ? 0 : f.Length);

        long free = new DriveInfo(driveRoot).AvailableFreeSpace;
        long needed = toCopy + Math.Max(toCopy / 20, 200L << 20); // margen: 5 % o 200 MB
        // Estimación inicial (se ajusta al empezar con la velocidad real): ~40 MB/s y un poco por archivo
        var estimate = TimeSpan.FromSeconds(toCopy * 2.0 / (40.0 * (1 << 20)) + files.Count * 0.01);

        string? problem = free < needed
            ? L.T($"Not enough space in the destination: {Fmt(needed)} needed (with a margin), {Fmt(free)} free.", $"No hay espacio suficiente en el destino: se necesitan {Fmt(needed)} (con margen) y hay {Fmt(free)} libres.")
            : null;
        return new Check(problem, files.Count, bytes, toCopy, free, needed, estimate, existing);
    }

    static bool IsOurs(string path) =>
        path.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase)
        || Path.GetFileName(path).StartsWith(MoveJournal.FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Arma el registro (o pone al día el que ya existía): archivos nuevos quedan pendientes,
    /// los que cambiaron en el origen se vuelven a copiar y los que ya no existen se quitan.
    /// </summary>
    public static MoveJournal Plan(string source, string destRoot, bool move, MoveJournal? existing)
    {
        source = Path.TrimEndingDirectorySeparator(source);
        var j = existing ?? new MoveJournal { Source = source, Dest = destRoot, Move = move };
        j.Dest = destRoot;
        j.Move = move;
        j.Phase = MoveJournal.PhaseCopying;

        var old = j.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var list = new List<MoveEntry>();
        foreach (var path in Directory.EnumerateFiles(source, "*", Everything).Where(f => !IsOurs(f)))
        {
            var fi = new FileInfo(path);
            var rel = Path.GetRelativePath(source, path);
            var time = fi.LastWriteTimeUtc.Ticks;
            if (old.Remove(rel, out var e) && e.Size == fi.Length && e.Time == time && e.State != MoveState.Error)
                list.Add(e);
            else
                list.Add(new MoveEntry { Path = rel, Size = fi.Length, Time = time, State = MoveState.Pendiente });
        }
        // Ya no están en el origen: si se había copiado, se quita la copia (no debe "revivir")
        foreach (var gone in old.Values)
            if (gone.State != MoveState.Eliminado)
                TryDelete(Path.Combine(destRoot, gone.Path));

        j.Files = list;
        j.Dirs = Directory.EnumerateDirectories(source, "*", Everything)
            .Select(d => Path.GetRelativePath(source, d)).ToList();
        Directory.CreateDirectory(destRoot);
        j.Save();
        return j;
    }

    public record Progress(int Done, int Total, long Bytes, long TotalBytes, string Current, double BytesPerSecond);

    /// <summary>Copia y verifica todo lo que falta. Se puede cancelar: lo ya verificado se conserva.</summary>
    public static void CopyAll(MoveJournal j, IProgress<Progress> progress, CancellationToken ct)
    {
        foreach (var d in j.Dirs) Directory.CreateDirectory(Path.Combine(j.Dest, d));

        long totalBytes = j.TotalBytes;
        long doneBytes = j.VerifiedBytes;
        int done = j.VerifiedCount;
        long copiedThisRun = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var lastSave = clock.ElapsedMilliseconds;
        double Speed() => clock.Elapsed.TotalSeconds > 0.5 ? copiedThisRun / clock.Elapsed.TotalSeconds : 0;

        try
        {
            foreach (var e in j.Files)
            {
                if (e.State is MoveState.Verificado or MoveState.Eliminado)
                {
                    // ¿Sigue estando la copia? (alguien pudo borrarla mientras tanto)
                    var existing = new FileInfo(Path.Combine(j.Dest, e.Path));
                    if (existing.Exists && existing.Length == e.Size) continue;
                    e.State = MoveState.Pendiente;
                    done--; doneBytes -= e.Size;
                }
                ct.ThrowIfCancellationRequested();
                progress.Report(new Progress(done, j.Files.Count, doneBytes, totalBytes, e.Path, Speed()));

                var src = Path.Combine(j.Source, e.Path);
                var dst = Path.Combine(j.Dest, e.Path);
                try
                {
                    if (e.State != MoveState.Copiado || e.Hash == null || !File.Exists(dst))
                    {
                        e.Hash = CopyFile(src, dst, ct, n => copiedThisRun += n);
                        e.State = MoveState.Copiado;
                    }
                    // Verificación: tamaño y SHA-256 de la copia contra los del origen
                    var fi = new FileInfo(dst);
                    if (fi.Length != e.Size) throw new IOException(L.T("The size of the copy does not match the original.", "El tamaño de la copia no coincide con el original."));
                    if (!Hash(dst, ct).Equals(e.Hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(L.T("The copy is not identical to the original (different SHA-256).", "La copia no es idéntica al original (SHA-256 distinto)."));
                    e.State = MoveState.Verificado;
                    e.Error = null;
                    done++; doneBytes += e.Size;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    e.State = MoveState.Error;
                    e.Error = ex is FileNotFoundException or DirectoryNotFoundException && !Directory.Exists(j.Source)
                        ? L.T("The source cannot be accessed (disk disconnected?).", "No se puede acceder al origen (¿disco desconectado?).") : ex.Explain();
                    TryDelete(dst + PartSuffix);
                }

                if (clock.ElapsedMilliseconds - lastSave > 1000) { j.Save(); lastSave = clock.ElapsedMilliseconds; }
            }
            progress.Report(new Progress(done, j.Files.Count, doneBytes, totalBytes, "", Speed()));
        }
        finally
        {
            try { j.Save(); } catch { /* el destino pudo desconectarse */ }
        }
    }

    /// <summary>Copia a un archivo temporal y lo renombra al final (nunca queda un archivo a medias con el nombre real).
    /// Devuelve el SHA-256 del origen, calculado mientras se lee.</summary>
    internal static string CopyFile(string src, string dst, CancellationToken ct, Action<long> copied)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var part = dst + PartSuffix;
        string hash;
        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        using (var sha = SHA256.Create())
        {
            var buf = new byte[1 << 20];
            int n;
            while ((n = input.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.TransformBlock(buf, 0, n, null, 0);
                output.Write(buf, 0, n);
                copied(n);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            hash = Convert.ToHexString(sha.Hash!);
            output.Flush(true); // que quede realmente escrito en el disco
        }
        var si = new FileInfo(src);
        File.Move(part, dst, overwrite: true);
        try
        {
            File.SetCreationTimeUtc(dst, si.CreationTimeUtc);
            File.SetLastWriteTimeUtc(dst, si.LastWriteTimeUtc);
            File.SetAttributes(dst, si.Attributes & ~FileAttributes.ReadOnly);
        }
        catch { /* no es grave */ }
        return hash;
    }

    internal static string Hash(string path, CancellationToken ct)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var sha = SHA256.Create();
        var buf = new byte[1 << 20];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    public record DeleteResult(int Deleted, long FreedBytes, List<string> Errors, bool SourceMissing);

    /// <summary>
    /// Borra del origen solo los archivos verificados (paso aparte, con confirmación previa).
    /// Si el origen no está accesible, no se marca nada como eliminado.
    /// </summary>
    public static DeleteResult DeleteSource(MoveJournal j, IProgress<Progress>? progress)
    {
        if (!Directory.Exists(j.Source))
            return new DeleteResult(0, 0, new(), SourceMissing: true);

        int deleted = 0, i = 0;
        long freed = 0;
        var errors = new List<string>();
        foreach (var e in j.Files)
        {
            i++;
            if (e.State != MoveState.Verificado) continue;
            var src = Path.Combine(j.Source, e.Path);
            try
            {
                if (!Directory.Exists(j.Source)) return new DeleteResult(deleted, freed, errors, SourceMissing: true);
                var fi = new FileInfo(src);
                if (fi.Exists)
                {
                    // Si cambió después de verificarse, no se borra
                    if (fi.Length != e.Size || fi.LastWriteTimeUtc.Ticks != e.Time)
                        throw new IOException(L.T("It changed after being copied; not deleted.", "Cambió después de copiarse; no se borra."));
                    if (fi.IsReadOnly) fi.IsReadOnly = false;
                    fi.Delete();
                    freed += e.Size;
                }
                e.State = MoveState.Eliminado;
                deleted++;
            }
            catch (Exception ex) { errors.Add($"• {e.Path}: {ex.Explain()}"); }
            if (i % 50 == 0)
            {
                progress?.Report(new Progress(i, j.Files.Count, 0, 0, e.Path, 0));
                try { j.Save(); } catch { }
            }
        }

        // Carpetas que quedaron vacías (de adentro hacia afuera) y la carpeta principal vieja si quedó vacía
        foreach (var d in j.Dirs.OrderByDescending(d => d.Length))
            TryDeleteEmptyDir(Path.Combine(j.Source, d));
        TryDeleteEmptyDir(j.Source);
        try { j.Save(); } catch { }
        return new DeleteResult(deleted, freed, errors, SourceMissing: false);
    }

    /// <summary>Deshacer: borra del destino lo que copió este traslado (nunca toca el origen).</summary>
    public static void Undo(MoveJournal j)
    {
        foreach (var e in j.Files)
        {
            TryDelete(Path.Combine(j.Dest, e.Path) + PartSuffix);
            if (e.State is MoveState.Copiado or MoveState.Verificado or MoveState.Error)
                TryDelete(Path.Combine(j.Dest, e.Path));
        }
        foreach (var d in j.Dirs.OrderByDescending(d => d.Length))
            TryDeleteEmptyDir(Path.Combine(j.Dest, d));
        TryDelete(MoveJournal.PathIn(j.Dest));
        if (LibraryService.IsProjectFolder(j.Dest)) TryDeleteEmptyDir(j.Dest); // una carpeta de la persona se deja, aunque quede vacía
    }

    /// <summary>Al terminar: se borra el registro.</summary>
    public static void Finish(MoveJournal j) => TryDelete(MoveJournal.PathIn(j.Dest));

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    static void TryDeleteEmptyDir(string dir)
    {
        try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch { }
    }

    public static string Fmt(long b) =>
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.##} GB" :
        b >= 1L << 20 ? $"{b / (double)(1L << 20):0.#} MB" :
        b >= 1L << 10 ? $"{b / 1024.0:0} KB" : $"{b} B";

    public static string FmtTime(TimeSpan t) =>
        t.TotalSeconds < 60 ? L.T("less than a minute", "menos de un minuto") :
        t.TotalMinutes < 60 ? L.T($"about {Math.Ceiling(t.TotalMinutes):0} min", $"unos {Math.Ceiling(t.TotalMinutes):0} min") :
        L.T($"about {t.TotalHours:0.#} h", $"unas {t.TotalHours:0.#} h");
}
