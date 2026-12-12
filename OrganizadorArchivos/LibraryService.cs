using System.Runtime.InteropServices;
using System.Text.Json;

namespace OrganizadorArchivos;

/// <summary>
/// Maneja la carpeta del proyecto, que se crea dentro de la carpeta elegida:
///   CarpetaElegida\Archivum\2025\...           archivos del año 2025
///   CarpetaElegida\Archivum\2026\...           archivos del año 2026
///   CarpetaElegida\Archivum\biblioteca.json    etiquetas y datos de cada archivo
/// </summary>
public class LibraryService
{
    /// <summary>Nombre de la carpeta que contiene las carpetas de año.</summary>
    public const string ProjectFolderName = "Archivum";
    /// <summary>Nombre que tenía esa carpeta antes de que la app se llamara Archivum. Se sigue aceptando.</summary>
    public const string LegacyFolderName = "databaul";
    public const string DataFileName = "biblioteca.json";
    static readonly int[] DefaultYears = { 2025, 2026 };
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Todos los archivos, en subcarpetas también, sin ocultos/de sistema ni carpetas sin permiso.</summary>
    static readonly EnumerationOptions AllVisibleFiles = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    static readonly System.Text.RegularExpressions.Regex CachePattern = new(
        @"\.blend\d+$|\.tmp$|~$|^~\$|^\.~lock\.|^thumbs\.db$|^desktop\.ini$|^\.ds_store$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Archivos de caché o temporales que no se muestran ni se suben: copias de seguridad de Blender
    /// (.blend1, .blend2…), temporales (.tmp, «archivo~», «~$doc.docx» de Office) y los que crea Windows/Mac
    /// (Thumbs.db, desktop.ini, .DS_Store).
    /// </summary>
    public static bool IsCacheFile(string path) => CachePattern.IsMatch(Path.GetFileName(path));

    static IEnumerable<string> VisibleFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*", AllVisibleFiles).Where(f => !IsCacheFile(f));

    /// <param name="chosenFolder">
    /// Carpeta elegida por el usuario. Si ya se llama "Archivum" (o "databaul", el nombre anterior) se usa tal cual;
    /// si no, se usa (y crea) la subcarpeta "Archivum" dentro de ella.
    /// </param>
    public LibraryService(string chosenFolder)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(chosenFolder);
        bool isProjectFolder = IsProjectFolder(trimmed);
        Root = isProjectFolder ? trimmed : Path.Combine(trimmed, ProjectFolderName);
        if (!isProjectFolder)
        {
            // Biblioteca creada con el nombre anterior: se usa esa, en vez de empezar una vacía al lado
            var legacy = Path.Combine(trimmed, LegacyFolderName);
            if (!File.Exists(Path.Combine(Root, DataFileName)) && File.Exists(Path.Combine(legacy, DataFileName))) Root = legacy;
            else MigrateOldLayout(trimmed, Root);
        }
        Directory.CreateDirectory(Root);
    }

    /// <summary>¿La carpeta ya es la de una biblioteca, por su nombre (actual o anterior)?</summary>
    public static bool IsProjectFolder(string folder)
    {
        var name = Path.GetFileName(folder);
        return name.Equals(ProjectFolderName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(LegacyFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Versiones anteriores guardaban 2025, 2026 y biblioteca.json directamente en la carpeta elegida.
    /// Si se encuentra esa estructura (y aún no existe "Archivum"), se mueve adentro de "Archivum".
    /// </summary>
    static void MigrateOldLayout(string parent, string root)
    {
        var oldData = Path.Combine(parent, DataFileName);
        if (!File.Exists(oldData) || Directory.Exists(root)) return;

        Directory.CreateDirectory(root);
        File.Move(oldData, Path.Combine(root, DataFileName));

        var oldLibrary = JsonSerializer.Deserialize<Library>(File.ReadAllText(Path.Combine(root, DataFileName)));
        var years = (oldLibrary?.Years ?? new()).Concat(DefaultYears).Distinct();
        foreach (var y in years)
        {
            var oldYearDir = Path.Combine(parent, y.ToString());
            if (Directory.Exists(oldYearDir))
                Directory.Move(oldYearDir, Path.Combine(root, y.ToString()));
        }
    }

    public string Root { get; }
    public Library Data { get; private set; } = new();

    string DataPath => Path.Combine(Root, DataFileName);
    public string YearFolder(int year) => Path.Combine(Root, year.ToString());
    public string FullPath(FileEntry e) => Path.Combine(YearFolder(e.Year), e.FileName);

    public void Load()
    {
        if (File.Exists(DataPath))
            Data = JsonSerializer.Deserialize<Library>(File.ReadAllText(DataPath)) ?? new();

        foreach (var y in DefaultYears)
            if (!Data.Years.Contains(y)) Data.Years.Add(y);

        Sync();
        EnsureBaseTags();
        Save();
    }

    /// <summary>
    /// Las etiquetas base («carpeta» y «Favorito») siempre existen. Si una carpeta tenía «Favorito»
    /// (de antes de esta regla), se le quita.
    /// </summary>
    void EnsureBaseTags()
    {
        if (!Data.Tags.Any(t => t.IsUnique))
            Data.Tags.Add(new FileTag { Name = FileTag.UniqueName, Color = "#7D8794" });
        if (!Data.Tags.Any(t => t.IsFavorite))
            Data.Tags.Add(new FileTag { Name = FileTag.FavoriteName, Color = "#B8963E" });
        var fav = Data.Tags.Where(t => t.IsFavorite).Select(t => t.Id).ToHashSet();
        foreach (var f in Data.Folders) f.TagIds.RemoveAll(fav.Contains);
    }

    /// <summary>Vuelve a revisar las carpetas (cuando se copió, borró o renombró algo desde el Explorador).</summary>
    public void Resync()
    {
        Sync();
        Save();
    }

    /// <summary>Pone la biblioteca al día con lo que realmente hay en las carpetas.</summary>
    void Sync()
    {
        // Carpetas de año creadas a mano (p. ej. "2027")
        foreach (var dir in Directory.GetDirectories(Root))
            if (int.TryParse(Path.GetFileName(dir), out var y) && y is >= 1900 and <= 2200 && !Data.Years.Contains(y))
                Data.Years.Add(y);

        foreach (var y in Data.Years)
            Directory.CreateDirectory(YearFolder(y));

        // Quitar registros de archivos que ya no existen
        // (y de archivos de caché como .blend1, que se ignoran; el archivo sigue en el disco)
        Data.Files.RemoveAll(f => !File.Exists(FullPath(f)) || IsCacheFile(f.FileName));

        // Quitar datos de carpetas que ya no existen (o de años que ya no están)
        Data.Folders.RemoveAll(f => !Data.Years.Contains(f.Year) || string.IsNullOrEmpty(f.Path)
                                    || !Directory.Exists(FolderFullPath(f.Year, f.Path)));

        // Descartes de duplicados de archivos que ya no existen
        var fileIds = Data.Files.Select(f => f.Id).ToHashSet();
        Data.DupIgnored.RemoveAll(k => k.Split('|') is not [var a, var b] || !fileIds.Contains(a) || !fileIds.Contains(b));

        // Quitar referencias a etiquetas borradas
        var tagIds = Data.Tags.Select(t => t.Id).ToHashSet();
        foreach (var f in Data.Files)
            f.TagIds.RemoveAll(id => !tagIds.Contains(id));
        foreach (var f in Data.Folders)
            f.TagIds.RemoveAll(id => !tagIds.Contains(id));

        // Agregar archivos copiados a mano dentro de las carpetas de año (incluidas subcarpetas)
        foreach (var y in Data.Years)
        {
            var yearDir = YearFolder(y);
            var known = Data.Files.Where(f => f.Year == y)
                .Select(f => f.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var path in VisibleFiles(yearDir))
            {
                var relative = Path.GetRelativePath(yearDir, path);
                if (known.Add(relative))
                    Data.Files.Add(new FileEntry { FileName = relative, Year = y, AddedAt = File.GetCreationTime(path) });
            }
        }

        if (!Data.FolderTagsMigrated)
        {
            MoveUploadTagsToFolders();
            Data.FolderTagsMigrated = true;
        }
    }

    /// <summary>
    /// Versiones anteriores ponían las etiquetas de una carpeta subida en cada uno de sus archivos.
    /// Si todos los archivos de una carpeta (de primer nivel) tienen exactamente las mismas etiquetas,
    /// esas etiquetas pasan a la carpeta y se quitan de los archivos.
    /// </summary>
    void MoveUploadTagsToFolders()
    {
        foreach (var group in Data.Files
                     .Where(f => f.FileName.Contains(Path.DirectorySeparatorChar))
                     .GroupBy(f => (f.Year, Top: f.FileName.Split(Path.DirectorySeparatorChar)[0].ToLowerInvariant())))
        {
            var files = group.ToList();
            if (files.Count < 2 || files[0].TagIds.Count == 0) continue;
            var set = files[0].TagIds.ToHashSet();
            if (!files.All(f => f.TagIds.ToHashSet().SetEquals(set))) continue;

            var topName = files[0].FileName.Split(Path.DirectorySeparatorChar)[0];
            var folder = GetOrAddFolder(group.Key.Year, topName);
            folder.TagIds = folder.TagIds.Union(set).ToList();
            foreach (var f in files) f.TagIds.Clear();
        }
    }

    // ---------- Carpetas ----------

    public string FolderFullPath(int year, string relativePath) =>
        relativePath.Length == 0 ? YearFolder(year) : Path.Combine(YearFolder(year), relativePath);

    /// <summary>¿«path» está dentro de la carpeta «folder»? (rutas relativas al año)</summary>
    public static bool IsUnder(string path, string folder) =>
        folder.Length == 0 || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public FolderEntry? GetFolder(int year, string relativePath) =>
        Data.Folders.FirstOrDefault(f => f.Year == year && f.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    public FolderEntry GetOrAddFolder(int year, string relativePath)
    {
        var f = GetFolder(year, relativePath);
        if (f != null) return f;
        f = new FolderEntry { Year = year, Path = relativePath, AddedAt = SafeCreationTime(FolderFullPath(year, relativePath)) };
        Data.Folders.Add(f);
        return f;
    }

    static DateTime SafeCreationTime(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetCreationTime(dir) : DateTime.Now; } catch { return DateTime.Now; }
    }

    /// <summary>Subcarpetas (rutas relativas al año) dentro de una carpeta; recursivo si se pide.</summary>
    public List<string> SubFolders(int year, string relativePath, bool recursive)
    {
        var dir = FolderFullPath(year, relativePath);
        if (!Directory.Exists(dir)) return new();
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
            RecurseSubdirectories = recursive,
        };
        var yearDir = YearFolder(year);
        return Directory.EnumerateDirectories(dir, "*", opts).Select(d => Path.GetRelativePath(yearDir, d)).ToList();
    }

    /// <summary>Cambia las etiquetas de una carpeta (no toca las de sus archivos).</summary>
    public void SetFolderTags(int year, string relativePath, IEnumerable<string> tagIds)
    {
        // «Favorito» es solo para archivos
        var fav = Data.Tags.Where(t => t.IsFavorite).Select(t => t.Id).ToHashSet();
        GetOrAddFolder(year, relativePath).TagIds = tagIds.Where(id => !fav.Contains(id)).Distinct().ToList();
    }

    /// <summary>La etiqueta base «Favorito».</summary>
    public FileTag? FavoriteTag => Data.Tags.FirstOrDefault(t => t.IsFavorite);

    /// <summary>Datos guardados de una carpeta (se crean si no existen).</summary>
    public FolderEntry Folder(int year, string relativePath) => GetOrAddFolder(year, relativePath);

    /// <summary>Mueve una carpeta completa a otro año (en la misma ruta), con todo su contenido.</summary>
    public void ChangeFolderYear(int year, string relativePath, int newYear)
    {
        if (year == newYear) return;
        var oldDir = FolderFullPath(year, relativePath);
        var parent = Path.GetDirectoryName(relativePath) ?? "";
        var targetParent = FolderFullPath(newYear, parent);
        Directory.CreateDirectory(targetParent);
        var name = UniqueName(targetParent, Path.GetFileName(relativePath), isFolder: true);
        var newRelative = parent.Length == 0 ? name : Path.Combine(parent, name);
        Directory.Move(oldDir, Path.Combine(targetParent, name));
        RemoveEmptyFolders(Path.GetDirectoryName(oldDir)!, YearFolder(year));

        string Rebase(string p) => newRelative + p.Substring(relativePath.Length);
        foreach (var f in Data.Files.Where(f => f.Year == year && IsUnder(f.FileName, relativePath)))
        {
            f.Year = newYear;
            f.FileName = Rebase(f.FileName);
        }
        foreach (var f in Data.Folders.Where(f => f.Year == year &&
                     (f.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase) || IsUnder(f.Path, relativePath))))
        {
            f.Year = newYear;
            f.Path = Rebase(f.Path);
        }
    }

    // ---------- Cambiar nombre ----------

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Revisa un nombre nuevo. Devuelve el problema, o null si se puede usar.</summary>
    public static string? CheckName(string dir, string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) return "Escribe un nombre.";
        var bad = newName.Where(c => Path.GetInvalidFileNameChars().Contains(c)).Distinct().ToList();
        if (bad.Count > 0) return "El nombre no puede tener estos caracteres:  \\ / : * ? \" < > |";
        if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(newName))) return "Windows no permite ese nombre.";
        if (newName.Length > 200) return "El nombre es demasiado largo.";
        bool onlyCase = newName.Equals(oldName, StringComparison.OrdinalIgnoreCase);
        if (!onlyCase && (File.Exists(Path.Combine(dir, newName)) || Directory.Exists(Path.Combine(dir, newName))))
            return "Ya hay un archivo o carpeta con ese nombre aquí.";
        return null;
    }

    /// <summary>Cambia el nombre de un archivo (se queda en la misma carpeta).</summary>
    public void RenameFile(FileEntry entry, string newName)
    {
        var oldPath = FullPath(entry);
        var dir = Path.GetDirectoryName(oldPath)!;
        var error = CheckName(dir, Path.GetFileName(oldPath), newName);
        if (error != null) throw new IOException(error);
        File.Move(oldPath, Path.Combine(dir, newName));
        var sub = Path.GetDirectoryName(entry.FileName) ?? "";
        entry.FileName = sub.Length == 0 ? newName : Path.Combine(sub, newName);
    }

    /// <summary>Cambia el nombre de una carpeta y actualiza todo lo que tiene adentro.</summary>
    public void RenameFolder(int year, string relativePath, string newName)
    {
        var oldDir = FolderFullPath(year, relativePath);
        var parentDir = Path.GetDirectoryName(oldDir)!;
        var error = CheckName(parentDir, Path.GetFileName(oldDir), newName);
        if (error != null) throw new IOException(error);

        var newDir = Path.Combine(parentDir, newName);
        if (newName.Equals(Path.GetFileName(oldDir), StringComparison.OrdinalIgnoreCase))
        {
            // Solo cambian mayúsculas/minúsculas: Windows necesita un paso intermedio
            var temp = Path.Combine(parentDir, Guid.NewGuid().ToString("N"));
            Directory.Move(oldDir, temp);
            Directory.Move(temp, newDir);
        }
        else Directory.Move(oldDir, newDir);

        var parent = Path.GetDirectoryName(relativePath) ?? "";
        var newRelative = parent.Length == 0 ? newName : Path.Combine(parent, newName);
        string Rebase(string p) => newRelative + p.Substring(relativePath.Length);
        foreach (var f in Data.Files.Where(f => f.Year == year && IsUnder(f.FileName, relativePath)))
            f.FileName = Rebase(f.FileName);
        foreach (var f in Data.Folders.Where(f => f.Year == year &&
                     (f.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase) || IsUnder(f.Path, relativePath))))
            f.Path = Rebase(f.Path);
    }

    /// <summary>Envía una carpeta completa a la papelera.</summary>
    public void DeleteFolder(int year, string relativePath)
    {
        var dir = FolderFullPath(year, relativePath);
        if (Directory.Exists(dir)) SendToRecycleBin(dir);
        Data.Files.RemoveAll(f => f.Year == year && IsUnder(f.FileName, relativePath));
        Data.Folders.RemoveAll(f => f.Year == year &&
            (f.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase) || IsUnder(f.Path, relativePath)));
    }

    public void Save()
    {
        var tmp = DataPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Data, JsonOptions));
        File.Move(tmp, DataPath, overwrite: true);
    }

    // ---------- Subir archivos y carpetas ----------

    /// <summary>Una copia pendiente: archivo de origen y ruta destino relativa a la carpeta del año.</summary>
    public record ImportJob(string Source, string TargetRelative);

    /// <summary>¿La ruta está dentro de la carpeta principal? (no se puede subir dentro de sí misma)</summary>
    public bool IsInsideRoot(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root));
        return full.Equals(root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decide dónde irá cada archivo, sin copiar nada todavía.
    /// Los archivos sueltos van a la carpeta del año; cada carpeta se copia completa
    /// (con sus subcarpetas) dentro de la carpeta del año. Si el nombre ya existe se agrega " (1)".
    /// </summary>
    public List<ImportJob> PlanImport(IEnumerable<string> files, IEnumerable<string> folders, int year,
        List<string>? topFolders = null)
    {
        var yearDir = YearFolder(year);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var jobs = new List<ImportJob>();

        foreach (var file in files.Where(f => !IsCacheFile(f)))
        {
            var name = UniqueName(yearDir, Path.GetFileName(file), reserved);
            jobs.Add(new ImportJob(file, name));
        }

        foreach (var folder in folders)
        {
            var trimmed = Path.TrimEndingDirectorySeparator(folder);
            var folderName = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(folderName)) folderName = "Unidad " + trimmed[0]; // p. ej. "D:\" -> "Unidad D"
            var top = UniqueName(yearDir, folderName, reserved, isFolder: true);
            topFolders?.Add(top);

            foreach (var file in VisibleFiles(trimmed))
                jobs.Add(new ImportJob(file, Path.Combine(top, Path.GetRelativePath(trimmed, file))));
        }
        return jobs;
    }

    /// <summary>Cuántos archivos (visibles) hay en una carpeta, contando subcarpetas.</summary>
    public static int CountFiles(string folder) =>
        VisibleFiles(folder).Count();

    /// <summary>Copia un archivo según el plan (se puede llamar desde un hilo en segundo plano).</summary>
    public void CopyJob(ImportJob job, int year)
    {
        var target = Path.Combine(YearFolder(year), job.TargetRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(job.Source, target);
    }

    /// <summary>Registra en la biblioteca un archivo ya copiado.</summary>
    public FileEntry AddEntry(string relativePath, int year, IEnumerable<string> tagIds)
    {
        var entry = new FileEntry { FileName = relativePath, Year = year, TagIds = tagIds.Distinct().ToList() };
        Data.Files.Add(entry);
        return entry;
    }

    /// <summary>Mueve el archivo a la carpeta de otro año (conservando su subcarpeta).</summary>
    public void ChangeYear(FileEntry entry, int newYear)
    {
        if (entry.Year == newYear) return;
        var oldPath = FullPath(entry);
        var subDir = Path.GetDirectoryName(entry.FileName) ?? "";
        var dir = Path.Combine(YearFolder(newYear), subDir);
        Directory.CreateDirectory(dir);
        var name = UniqueName(dir, Path.GetFileName(entry.FileName));
        File.Move(oldPath, Path.Combine(dir, name));
        RemoveEmptyFolders(Path.GetDirectoryName(oldPath)!, YearFolder(entry.Year));
        entry.Year = newYear;
        entry.FileName = Path.Combine(subDir, name);
    }

    /// <summary>Envía el archivo a la papelera de reciclaje.</summary>
    public void Delete(FileEntry entry)
    {
        var path = FullPath(entry);
        if (File.Exists(path)) SendToRecycleBin(path);
        Data.Files.Remove(entry); // la carpeta se queda aunque quede vacía (como en el Explorador)
    }

    /// <summary>Borra subcarpetas que quedaron vacías, subiendo hasta (sin incluir) la carpeta del año.</summary>
    static void RemoveEmptyFolders(string dir, string stopAt)
    {
        try
        {
            var stop = Path.TrimEndingDirectorySeparator(stopAt);
            while (!Path.TrimEndingDirectorySeparator(dir).Equals(stop, StringComparison.OrdinalIgnoreCase)
                   && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir);
                dir = Path.GetDirectoryName(dir)!;
            }
        }
        catch { /* no es grave si no se puede borrar */ }
    }

    public void AddYear(int year)
    {
        if (!Data.Years.Contains(year)) Data.Years.Add(year);
        Directory.CreateDirectory(YearFolder(year));
    }

    public void DeleteTag(FileTag tag)
    {
        Data.Tags.Remove(tag);
        foreach (var f in Data.Files) f.TagIds.Remove(tag.Id);
        foreach (var f in Data.Folders) f.TagIds.Remove(tag.Id);
    }

    /// <summary>Cuántos archivos y carpetas tienen la etiqueta.</summary>
    public int CountFilesWithTag(FileTag tag) =>
        Data.Files.Count(f => f.TagIds.Contains(tag.Id)) + Data.Folders.Count(f => f.TagIds.Contains(tag.Id));

    /// <summary>
    /// Fusiona <paramref name="source"/> en <paramref name="target"/>: lo que tenía el origen pasa a tener el destino
    /// (sin repetirlo) y el origen se elimina. Devuelve cuántos archivos y carpetas cambiaron.
    /// </summary>
    public int MergeTag(FileTag source, FileTag target)
    {
        int changed = 0;
        foreach (var ids in Data.Files.Select(f => f.TagIds).Concat(Data.Folders.Select(f => f.TagIds)))
        {
            if (!ids.Remove(source.Id)) continue;
            while (ids.Remove(source.Id)) { }
            if (!ids.Contains(target.Id)) ids.Add(target.Id);
            changed++;
        }
        Data.Tags.Remove(source);
        return changed;
    }

    /// <summary>Etiquetas que ningún archivo ni carpeta usa (sin contar las etiquetas base).</summary>
    public List<FileTag> UnusedTags() =>
        Data.Tags.Where(t => !t.IsBase && CountFilesWithTag(t) == 0).ToList();

    /// <summary>
    /// "foto.jpg" -> "foto (1).jpg" si ya existe (como archivo o carpeta, o ya reservado en este envío).
    /// Para carpetas no se separa la extensión ("Viaje.2025" -> "Viaje.2025 (1)").
    /// </summary>
    static string UniqueName(string dir, string name, HashSet<string>? reserved = null, bool isFolder = false)
    {
        bool Taken(string n) =>
            File.Exists(Path.Combine(dir, n)) || Directory.Exists(Path.Combine(dir, n)) || (reserved?.Contains(n) ?? false);

        var result = name;
        if (Taken(name))
        {
            var baseName = isFolder ? name : Path.GetFileNameWithoutExtension(name);
            var ext = isFolder ? "" : Path.GetExtension(name);
            for (int i = 1; ; i++)
            {
                result = $"{baseName} ({i}){ext}";
                if (!Taken(result)) break;
            }
        }
        reserved?.Add(result);
        return result;
    }

    // ---- Papelera de reciclaje (API de Windows) ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    static void SendToRecycleBin(string path)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + '\0', // la API exige doble terminador nulo
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        int result = SHFileOperation(ref op);
        if (result != 0 || op.fAnyOperationsAborted)
            throw new IOException($"No se pudo enviar a la papelera (código {result}).");
    }
}
