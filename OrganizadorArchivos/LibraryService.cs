using System.Runtime.InteropServices;
using System.Text.Json;

namespace OrganizadorArchivos;

/// <summary>
/// Maneja la carpeta principal: la que elija la persona, o una «Archivum» creada dentro de ella.
///   CarpetaPrincipal\2026\...           una carpeta por cada tema, con el nombre que se quiera
///   CarpetaPrincipal\Fotos\...          (las primeras versiones las hacían por año, y en el código se siguen llamando «Year»)
///   CarpetaPrincipal\biblioteca.json    etiquetas y datos de cada archivo
/// </summary>
public class LibraryService
{
    /// <summary>Nombre de la carpeta que contiene las demás.</summary>
    public const string ProjectFolderName = "Archivum";
    /// <summary>Nombre que tenía esa carpeta antes de que la app se llamara Archivum. Se sigue aceptando.</summary>
    public const string LegacyFolderName = "databaul";
    public const string DataFileName = "biblioteca.json";
    /// <summary>Años que creaban siempre las primeras versiones (solo para pasar bibliotecas muy viejas).</summary>
    static readonly string[] LegacyYears = { "2025", "2026" };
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
    /// <param name="exact">true = usar esa carpeta tal cual, sea cual sea su nombre.</param>
    public LibraryService(string chosenFolder, bool exact = false)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(chosenFolder);
        bool isProjectFolder = exact || IsProjectFolder(trimmed);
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

    static bool HasLibrary(string folder) => File.Exists(Path.Combine(folder, DataFileName));

    /// <summary>
    /// La biblioteca que ya hay en la carpeta elegida (en ella misma o en su «Archivum»), o null si no hay ninguna.
    /// </summary>
    public static string? FindExisting(string chosen)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
        if (IsProjectFolder(folder) || HasLibrary(folder)) return folder;
        return new[] { ProjectFolderName, LegacyFolderName }.Select(n => Path.Combine(folder, n)).FirstOrDefault(HasLibrary);
    }

    /// <summary>La biblioteca que contiene a esta carpeta (p. ej. si se eligió una de sus carpetas), o null.</summary>
    public static string? FindParentLibrary(string chosen)
    {
        for (var d = Directory.GetParent(Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen))); d != null; d = d.Parent)
            if (HasLibrary(d.FullName)) return d.FullName;
        return null;
    }

    /// <summary>
    /// ¿Se puede usar la carpeta tal cual? No un disco entero ni las carpetas generales de Windows (Documentos,
    /// Escritorio…): ahí se crea «Archivum» adentro, para que «Mover la carpeta principal» no se lleve todo lo demás.
    /// </summary>
    public static bool CanUseDirectly(string chosen)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(chosen));
        if (Path.GetDirectoryName(folder) == null) return false; // raíz de un disco
        string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var profile = Special(Environment.SpecialFolder.UserProfile);
        var general = new[]
        {
            profile, Path.Combine(profile, "Downloads"), Path.Combine(profile, "OneDrive"), Path.GetDirectoryName(profile) ?? "",
            Special(Environment.SpecialFolder.DesktopDirectory), Special(Environment.SpecialFolder.MyDocuments),
            Special(Environment.SpecialFolder.MyPictures), Special(Environment.SpecialFolder.MyMusic), Special(Environment.SpecialFolder.MyVideos),
        };
        var system = new[]
        {
            Special(Environment.SpecialFolder.Windows), Special(Environment.SpecialFolder.ProgramFiles),
            Special(Environment.SpecialFolder.ProgramFilesX86),
        };
        bool Same(string a) => a.Length > 0 && folder.Equals(Path.TrimEndingDirectorySeparator(a), StringComparison.OrdinalIgnoreCase);
        return !general.Any(Same)
            && !system.Any(s => Same(s) || s.Length > 0 && folder.StartsWith(s + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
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
        var years = (oldLibrary?.Years ?? new()).Concat(LegacyYears).Distinct();
        foreach (var y in years)
        {
            var oldYearDir = Path.Combine(parent, y);
            if (Directory.Exists(oldYearDir))
                Directory.Move(oldYearDir, Path.Combine(root, y));
        }
    }

    public string Root { get; }
    public Library Data { get; private set; } = new();

    string DataPath => Path.Combine(Root, DataFileName);
    public string YearFolder(string year) => Path.Combine(Root, year);
    public string FullPath(FileEntry e) => Path.Combine(YearFolder(e.Year), e.FileName);

    public void Load()
    {
        if (File.Exists(DataPath))
            Data = JsonSerializer.Deserialize<Library>(File.ReadAllText(DataPath)) ?? new();

        Sync();
        EnsureBaseTags();
        TagNewFolders();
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
            Data.Tags.Add(new FileTag { Name = FileTag.FavoriteName, Color = ColorUtil.Gold });
        // «Favorito» con el dorado apagado de antes pasa al dorado vivo (si se cambió a otro color, se respeta)
        foreach (var t in Data.Tags.Where(t => t.IsFavorite && string.Equals(t.Color, ColorUtil.GoldMuted, StringComparison.OrdinalIgnoreCase)))
            t.Color = ColorUtil.Gold;
        var fav = Data.Tags.Where(t => t.IsFavorite).Select(t => t.Id).ToHashSet();
        foreach (var f in Data.Folders) f.TagIds.RemoveAll(fav.Contains);
    }

    /// <summary>Vuelve a revisar las carpetas (cuando se copió, borró o renombró algo desde el Explorador).</summary>
    public void Resync()
    {
        Sync();
        TagNewFolders();
        Save();
    }

    /// <summary>
    /// Las carpetas que la app todavía no conocía (copiadas o movidas desde el Explorador, y las subcarpetas)
    /// reciben la etiqueta «carpeta». Las que ya tienen registro no se tocan: si el usuario le quitó
    /// la etiqueta a una, se respeta.
    /// </summary>
    void TagNewFolders()
    {
        var tag = FolderTag;
        if (tag == null) return;
        foreach (var y in Data.Years)
        {
            var known = Data.Folders.Where(f => f.Year == y).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in SubFolders(y, "", recursive: true))
                if (known.Add(path))
                    Data.Folders.Add(new FolderEntry
                    {
                        Year = y, Path = path, TagIds = { tag.Id }, AddedAt = SafeCreationTime(FolderFullPath(y, path)),
                        DiskCreated = Directory.GetCreationTimeUtc(FolderFullPath(y, path)).Ticks,
                    });
        }
    }

    /// <summary>La etiqueta base «carpeta».</summary>
    public FileTag? FolderTag => Data.Tags.FirstOrDefault(t => t.IsUnique);

    /// <summary>Pone la biblioteca al día con lo que realmente hay en las carpetas.</summary>
    void Sync()
    {
        // Si el disco no está conectado no hay nada que comparar (y no se debe dar todo por perdido)
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException(Root);

        // Las carpetas que hay ahora, también las creadas, renombradas o borradas desde el Explorador
        Data.Years.RemoveAll(y => !CanBeMainName(y) || !Directory.Exists(YearFolder(y)));
        foreach (var dir in Directory.GetDirectories(Root).Where(IsMainFolder))
        {
            var name = Path.GetFileName(dir);
            var known = Data.Years.FirstOrDefault(y => y.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (known == null) Data.Years.Add(name);
            else if (known != name) Relabel(known, name); // solo cambiaron mayúsculas o minúsculas
        }

        // Siempre debe haber al menos una
        if (Data.Years.Count == 0) AddYear(L.T("General", "General"));

        SyncWithDisk();

        // Descartes de duplicados de archivos que ya no existen
        var fileIds = Data.Files.Concat(Data.MissingFiles).Select(f => f.Id).ToHashSet();
        Data.DupIgnored.RemoveAll(k => k.Split('|') is not [var a, var b] || !fileIds.Contains(a) || !fileIds.Contains(b));

        // Quitar referencias a etiquetas borradas
        var tagIds = Data.Tags.Select(t => t.Id).ToHashSet();
        foreach (var ids in Data.Files.Concat(Data.MissingFiles).Select(f => f.TagIds)
                     .Concat(Data.Folders.Concat(Data.MissingFolders).Select(f => f.TagIds)))
            ids.RemoveAll(id => !tagIds.Contains(id));

        if (!Data.FolderTagsMigrated)
        {
            MoveUploadTagsToFolders();
            Data.FolderTagsMigrated = true;
        }
    }

    /// <summary>Cuánto se recuerdan los datos de algo que desapareció, por si vuelve o aparece en otro lugar.</summary>
    static readonly TimeSpan KeepMissing = TimeSpan.FromDays(30);

    static string DiskKey(string year, string path) => $"{year}|{path}".ToLowerInvariant();

    /// <summary>
    /// Compara los registros con el disco: lo que se movió o renombró desde el Explorador conserva sus datos,
    /// lo nuevo se agrega y lo que ya no está se quita.
    /// </summary>
    void SyncWithDisk()
    {
        // Lo que hay ahora (incluidas subcarpetas, sin ocultos ni archivos de caché como .blend1)
        var files = new Dictionary<string, MoveTracker.Found>();
        var folders = new Dictionary<string, (string Year, string Path, long Created)>();
        foreach (var y in Data.Years)
        {
            var yearDir = YearFolder(y);
            foreach (var fi in new DirectoryInfo(yearDir).EnumerateFiles("*", AllVisibleFiles))
            {
                if (IsCacheFile(fi.Name)) continue;
                var rel = Path.GetRelativePath(yearDir, fi.FullName);
                try
                {
                    files[DiskKey(y, rel)] = new(y, rel, fi.Length, fi.LastWriteTimeUtc.Ticks, fi.CreationTimeUtc.Ticks);
                }
                catch (FileNotFoundException) { /* desapareció mientras se revisaba */ }
            }
            foreach (var path in SubFolders(y, "", recursive: true))
                folders[DiskKey(y, path)] = (y, path, Directory.GetCreationTimeUtc(FolderFullPath(y, path)).Ticks);
        }

        // Lo que tenía registro y ya no está en su lugar
        Data.Files.RemoveAll(f => IsCacheFile(f.FileName));
        Data.Folders.RemoveAll(f => string.IsNullOrEmpty(f.Path));
        var lostFiles = Data.Files.Where(f => !Data.Years.Contains(f.Year) || !File.Exists(FullPath(f))).ToHashSet();
        var lostFolders = Data.Folders.Where(f => !Data.Years.Contains(f.Year) || !Directory.Exists(FolderFullPath(f.Year, f.Path))).ToHashSet();
        Data.Files.RemoveAll(lostFiles.Contains);
        Data.Folders.RemoveAll(lostFolders.Contains);

        // ¿Apareció en otro lugar?
        var knownFiles = Data.Files.Select(f => DiskKey(f.Year, f.FileName)).ToHashSet();
        var newFiles = files.Where(f => !knownFiles.Contains(f.Key)).Select(f => f.Value).ToList();
        var moved = new List<(string, string, string, string)>();
        foreach (var (old, now) in MoveTracker.MatchFiles(lostFiles.Concat(Data.MissingFiles), newFiles))
        {
            moved.Add((old.Year, old.FileName, now.Year, now.Path));
            (old.Year, old.FileName, old.MissingSince) = (now.Year, now.Path, null);
            lostFiles.Remove(old);
            Data.MissingFiles.Remove(old);
            Data.Files.Add(old);
            knownFiles.Add(DiskKey(now.Year, now.Path));
        }
        var knownFolders = Data.Folders.Select(f => DiskKey(f.Year, f.Path)).ToHashSet();
        var newFolders = folders.Where(f => !knownFolders.Contains(f.Key)).Select(f => f.Value).ToList();
        foreach (var (old, year, path) in MoveTracker.MatchFolders(lostFolders.Concat(Data.MissingFolders), newFolders, moved))
        {
            (old.Year, old.Path, old.MissingSince) = (year, path, null);
            lostFolders.Remove(old);
            Data.MissingFolders.Remove(old);
            Data.Folders.Add(old);
        }

        // Archivos nuevos de verdad
        foreach (var n in newFiles.Where(n => !knownFiles.Contains(DiskKey(n.Year, n.Path))))
            Data.Files.Add(new FileEntry { FileName = n.Path, Year = n.Year, AddedAt = new DateTime(n.Created, DateTimeKind.Utc).ToLocalTime() });

        // Lo que no apareció: se recuerda un tiempo, si tenía algo que valga la pena conservar
        var today = DateTime.Now;
        var folderTag = FolderTag?.Id;
        foreach (var f in lostFiles.Where(f => f.DiskTime != 0 && (f.TagIds.Count > 0 || f.Archived || !string.IsNullOrEmpty(f.Note))))
        {
            f.MissingSince = today;
            Data.MissingFiles.Add(f);
        }
        foreach (var f in lostFolders.Where(f => f.DiskCreated != 0 && !(f.TagIds.Count == 1 && f.TagIds[0] == folderTag)))
        {
            f.MissingSince = today;
            Data.MissingFolders.Add(f);
        }
        Data.MissingFiles.RemoveAll(f => today - f.MissingSince > KeepMissing);
        Data.MissingFolders.RemoveAll(f => today - f.MissingSince > KeepMissing);

        // Guardar cómo es cada uno ahora, para reconocerlo la próxima vez
        foreach (var f in Data.Files)
            if (files.TryGetValue(DiskKey(f.Year, f.FileName), out var d))
                (f.DiskSize, f.DiskTime, f.DiskCreated) = (d.Size, d.Modified, d.Created);
        foreach (var f in Data.Folders)
            if (folders.TryGetValue(DiskKey(f.Year, f.Path), out var d)) f.DiskCreated = d.Created;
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

    public string FolderFullPath(string year, string relativePath) =>
        relativePath.Length == 0 ? YearFolder(year) : Path.Combine(YearFolder(year), relativePath);

    /// <summary>¿«path» está dentro de la carpeta «folder»? (rutas relativas a su carpeta principal)</summary>
    public static bool IsUnder(string path, string folder) =>
        folder.Length == 0 || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    public FolderEntry? GetFolder(string year, string relativePath) =>
        Data.Folders.FirstOrDefault(f => f.Year == year && f.Path.Equals(relativePath, StringComparison.OrdinalIgnoreCase));

    public FolderEntry GetOrAddFolder(string year, string relativePath)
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

    /// <summary>Subcarpetas (rutas relativas a su carpeta principal) dentro de una carpeta; recursivo si se pide.</summary>
    public List<string> SubFolders(string year, string relativePath, bool recursive)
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
    public void SetFolderTags(string year, string relativePath, IEnumerable<string> tagIds)
    {
        // «Favorito» es solo para archivos
        var fav = Data.Tags.Where(t => t.IsFavorite).Select(t => t.Id).ToHashSet();
        GetOrAddFolder(year, relativePath).TagIds = tagIds.Where(id => !fav.Contains(id)).Distinct().ToList();
    }

    /// <summary>La etiqueta base «Favorito».</summary>
    public FileTag? FavoriteTag => Data.Tags.FirstOrDefault(t => t.IsFavorite);

    /// <summary>Datos guardados de una carpeta (se crean si no existen).</summary>
    public FolderEntry Folder(string year, string relativePath) => GetOrAddFolder(year, relativePath);

    /// <summary>Mueve una carpeta completa a otra carpeta principal (en la misma ruta), con todo su contenido.</summary>
    public void ChangeFolderYear(string year, string relativePath, string newYear)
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
        if (string.IsNullOrWhiteSpace(newName)) return L.T("Enter a name.", "Escribe un nombre.");
        var bad = newName.Where(c => Path.GetInvalidFileNameChars().Contains(c)).Distinct().ToList();
        if (bad.Count > 0) return L.T("The name cannot contain these characters:  \\ / : * ? \" < > |", "El nombre no puede tener estos caracteres:  \\ / : * ? \" < > |");
        if (ReservedNames.Contains(Path.GetFileNameWithoutExtension(newName))) return L.T("Windows does not allow that name.", "Windows no permite ese nombre.");
        if (newName.Length > 200) return L.T("The name is too long.", "El nombre es demasiado largo.");
        bool onlyCase = newName.Equals(oldName, StringComparison.OrdinalIgnoreCase);
        if (!onlyCase && (File.Exists(Path.Combine(dir, newName)) || Directory.Exists(Path.Combine(dir, newName))))
            return L.T("There is already a file or folder with that name here.", "Ya hay un archivo o carpeta con ese nombre aquí.");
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
    public void RenameFolder(string year, string relativePath, string newName)
    {
        var oldDir = FolderFullPath(year, relativePath);
        var parentDir = Path.GetDirectoryName(oldDir)!;
        var error = CheckName(parentDir, Path.GetFileName(oldDir), newName);
        if (error != null) throw new IOException(error);

        var newDir = Path.Combine(parentDir, newName);
        MoveFolder(oldDir, newDir);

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
    public void DeleteFolder(string year, string relativePath)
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

    /// <summary>Una copia pendiente: archivo de origen y ruta destino relativa a la carpeta elegida.</summary>
    /// <param name="Hidden">Oculto o de caché: solo viaja al mover una carpeta completa y no se registra en la biblioteca.</param>
    public record ImportJob(string Source, string TargetRelative, bool Hidden = false);

    static bool CanBeMainName(string name) => name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim('.', ' ').Length > 0;

    /// <summary>¿Esta carpeta, que está directamente en la principal, es una de las de la biblioteca?
    /// No las ocultas o de sistema, los accesos a otros lugares ni la del propio programa.</summary>
    static bool IsMainFolder(string dir)
    {
        try
        {
            var info = new DirectoryInfo(dir);
            return info.Exists && (info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && info.LinkTarget == null
                && !AppContext.BaseDirectory.StartsWith(Path.TrimEndingDirectorySeparator(info.FullName) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Las carpetas principales, por nombre.</summary>
    public List<string> MainFolders() => Data.Years.OrderBy(y => y, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>La carpeta principal con ese nombre, como está escrita en el disco (null si no hay).</summary>
    public string? FindMainFolder(string name) => Data.Years.FirstOrDefault(y => y.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Quita los espacios y puntos finales, que Windows no guarda.</summary>
    public static string CleanName(string name) => name.Trim().TrimEnd('.', ' ');

    /// <summary>Lo que pesa una carpeta principal con todo lo que tiene (también lo oculto). Puede tardar: va en segundo plano.</summary>
    public static long FolderSize(string dir, CancellationToken ct)
    {
        long total = 0;
        foreach (var folder in OwnFolders(dir))
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", AnyFileHere))
            {
                ct.ThrowIfCancellationRequested();
                try { total += file.Length; } catch (IOException) { /* desapareció mientras se sumaba */ }
            }
        return total;
    }

    /// <summary>Pasa los datos de una carpeta principal a su nombre nuevo (sin tocar el disco).</summary>
    void Relabel(string name, string newName)
    {
        Data.Years[Data.Years.IndexOf(name)] = newName;
        foreach (var f in Data.Files.Concat(Data.MissingFiles).Where(f => f.Year == name)) f.Year = newName;
        foreach (var f in Data.Folders.Concat(Data.MissingFolders).Where(f => f.Year == name)) f.Year = newName;
    }

    /// <summary>Cambia el nombre de una carpeta principal; sus archivos conservan etiquetas, notas e ideas.</summary>
    public void RenameMainFolder(string name, string newName)
    {
        if (CheckName(Root, name, newName) is { } error) throw new IOException(error);
        MoveFolder(YearFolder(name), YearFolder(newName));
        Relabel(name, newName);
    }

    /// <summary>
    /// Envía una carpeta principal completa a la papelera. Los datos de lo que tenía (etiquetas, notas, ideas) se recuerdan
    /// un tiempo, así que si se restaura desde la papelera vuelve como estaba.
    /// </summary>
    public void DeleteMainFolder(string name)
    {
        var dir = YearFolder(name);
        if (Directory.Exists(dir)) SendToRecycleBin(dir);

        var now = DateTime.Now;
        foreach (var f in Data.Files.Where(f => f.Year == name && f.DiskTime != 0)) { f.MissingSince = now; Data.MissingFiles.Add(f); }
        foreach (var f in Data.Folders.Where(f => f.Year == name && f.DiskCreated != 0)) { f.MissingSince = now; Data.MissingFolders.Add(f); }
        Data.Files.RemoveAll(f => f.Year == name);
        Data.Folders.RemoveAll(f => f.Year == name);
        Data.Years.Remove(name);
        Resync(); // siempre queda al menos una carpeta
    }

    /// <summary>Mueve o renombra una carpeta en el disco (cambiar solo mayúsculas necesita un paso intermedio).</summary>
    static void MoveFolder(string from, string to)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
        {
            var temp = Path.Combine(Path.GetDirectoryName(from)!, Guid.NewGuid().ToString("N"));
            Directory.Move(from, temp);
            Directory.Move(temp, to);
        }
        else Directory.Move(from, to);
    }

    /// <summary>¿Un cambio en esta ruta puede afectar a la biblioteca? (no los archivos sueltos de la carpeta principal)</summary>
    public bool AffectsLibrary(string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        var top = root + path[root.Length..].Split(Path.DirectorySeparatorChar)[0];
        // Si ya no existe, pudo ser una carpeta que se borró o cambió de nombre
        return Directory.Exists(top) ? IsMainFolder(top) : !File.Exists(top);
    }

    /// <summary>
    /// ¿La ruta es la carpeta principal o está dentro de una de sus carpetas? (eso no se puede subir: ya está en la biblioteca)
    /// Los archivos sueltos que haya en la carpeta principal sí se pueden subir.
    /// </summary>
    public bool IsInLibrary(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root));
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        return IsMainFolder(Path.Combine(root, full[(root.Length + 1)..].Split(Path.DirectorySeparatorChar)[0]));
    }

    /// <summary>
    /// Decide dónde irá cada archivo, sin copiar nada todavía.
    /// Los archivos sueltos van a la carpeta elegida; cada carpeta se copia completa
    /// (con sus subcarpetas) dentro de la carpeta elegida. Si el nombre ya existe se agrega " (1)".
    /// </summary>
    public List<ImportJob> PlanImport(IEnumerable<string> files, IEnumerable<string> folders, string year,
        List<string>? topFolders = null, bool move = false)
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
            if (string.IsNullOrEmpty(folderName)) folderName = L.T("Drive ", "Unidad ") + trimmed[0]; // p. ej. "D:\" -> "Unidad D"
            var top = UniqueName(yearDir, folderName, reserved, isFolder: true);
            topFolders?.Add(top);

            var visible = VisibleFiles(trimmed).ToList();
            foreach (var file in visible)
                jobs.Add(new ImportJob(file, Path.Combine(top, Path.GetRelativePath(trimmed, file))));
            if (!move) continue;

            // Al mover va la carpeta entera: también lo oculto, la caché (.blend1…) y las subcarpetas vacías
            var known = visible.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in OwnFolders(trimmed))
            {
                Directory.CreateDirectory(Path.Combine(yearDir, top, Path.GetRelativePath(trimmed, dir)));
                foreach (var file in Directory.EnumerateFiles(dir, "*", AnyFileHere).Where(f => !known.Contains(f)))
                    jobs.Add(new ImportJob(file, Path.Combine(top, Path.GetRelativePath(trimmed, file)), Hidden: true));
            }
        }
        return jobs;
    }

    static readonly EnumerationOptions AnyFileHere = new() { IgnoreInaccessible = true, AttributesToSkip = 0 };

    /// <summary>La carpeta y sus subcarpetas, sin entrar en accesos a otros lugares (junctions y enlaces).</summary>
    static IEnumerable<string> OwnFolders(string folder)
    {
        yield return folder;
        foreach (var sub in new DirectoryInfo(folder).EnumerateDirectories("*", AnyFileHere))
            if (sub.LinkTarget == null)
                foreach (var d in OwnFolders(sub.FullName)) yield return d;
    }

    /// <summary>
    /// ¿Se pueden quitar estas cosas de donde están? No un disco entero, una carpeta general de Windows, algo que
    /// contenga a la propia biblioteca o al programa, carpetas con enlaces a otros lugares, ni lo que ya es de la biblioteca.
    /// </summary>
    public bool CanMoveIn(IEnumerable<string> files, IEnumerable<string> folders)
    {
        bool Contains(string folder, string path) =>
            (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar).StartsWith(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        try
        {
            return !files.Any(IsInLibrary)
                && folders.All(f => CanUseDirectly(f) && !Contains(f, Root) && !Contains(f, AppContext.BaseDirectory)
                    && new DirectoryInfo(f).LinkTarget == null
                    && !OwnFolders(f).Any(d => new DirectoryInfo(d).EnumerateDirectories("*", AnyFileHere).Any(x => x.LinkTarget != null)));
        }
        catch { return false; } // algo no se pudo revisar: mejor solo copiar
    }

    /// <summary>Cuántos archivos (visibles) hay en una carpeta, contando subcarpetas.</summary>
    public static int CountFiles(string folder) =>
        VisibleFiles(folder).Count();

    /// <summary>Copia un archivo según el plan (se puede llamar desde un hilo en segundo plano).</summary>
    public void CopyJob(ImportJob job, string year)
    {
        var target = Path.Combine(YearFolder(year), job.TargetRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(job.Source, target);
    }

    /// <summary>
    /// Mueve un archivo según el plan. A otro disco: copia, comprueba que la copia sea idéntica y solo entonces borra el original.
    /// Devuelve un aviso si quedó en la biblioteca pero el original no se pudo quitar.
    /// </summary>
    public string? MoveJob(ImportJob job, string year)
    {
        var target = Path.Combine(YearFolder(year), job.TargetRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target)) throw new IOException(L.T("A file with that name already exists in the destination.", "Ya existe un archivo con ese nombre en el destino."));
        if (string.Equals(Path.GetPathRoot(Path.GetFullPath(job.Source)), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase))
        {
            File.Move(job.Source, target);
            return null;
        }

        try
        {
            var hash = RootMover.CopyFile(job.Source, target, CancellationToken.None, _ => { });
            if (!RootMover.Hash(target, CancellationToken.None).Equals(hash, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(target);
                throw new IOException(L.T("The copy is not identical to the original.", "La copia no es idéntica al original."));
            }
        }
        catch
        {
            try { File.Delete(target + RootMover.PartSuffix); } catch { /* no es grave: la app ignora los .tmp */ }
            throw;
        }
        try
        {
            var original = new FileInfo(job.Source);
            if (original.IsReadOnly) original.IsReadOnly = false;
            original.Delete();
            return null;
        }
        catch (Exception ex) { return ex.Explain(); }
    }

    /// <summary>Después de mover: quita las carpetas de origen que quedaron vacías (si algo no se pudo mover, se quedan).</summary>
    public static void RemoveMovedFolders(IEnumerable<string> folders)
    {
        foreach (var folder in folders)
            try
            {
                foreach (var dir in OwnFolders(Path.TrimEndingDirectorySeparator(folder)).OrderByDescending(d => d.Length).ToList())
                {
                    if (Directory.EnumerateFileSystemEntries(dir).Any()) continue;
                    var info = new DirectoryInfo(dir);
                    info.Attributes &= ~FileAttributes.ReadOnly; // las carpetas con ícono propio son «solo lectura»
                    info.Delete();
                }
            }
            catch { /* no es grave: queda una carpeta vacía */ }
    }

    /// <summary>Registra en la biblioteca un archivo ya copiado.</summary>
    public FileEntry AddEntry(string relativePath, string year, IEnumerable<string> tagIds)
    {
        var entry = new FileEntry { FileName = relativePath, Year = year, TagIds = tagIds.Distinct().ToList() };
        Data.Files.Add(entry);
        return entry;
    }

    /// <summary>Mueve el archivo a otra carpeta principal (conservando su subcarpeta).</summary>
    public void ChangeYear(FileEntry entry, string newYear)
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

    /// <summary>Borra subcarpetas que quedaron vacías, subiendo hasta (sin incluir) la carpeta elegida.</summary>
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

    /// <summary>Agrega una carpeta principal (la crea si no existe).</summary>
    public void AddYear(string year)
    {
        Directory.CreateDirectory(YearFolder(year));
        if (!Data.Years.Contains(year)) Data.Years.Add(year);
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
        // También en lo que se recuerda por si reaparece (no cuenta como cambiado)
        foreach (var ids in Data.MissingFiles.Select(f => f.TagIds).Concat(Data.MissingFolders.Select(f => f.TagIds)))
            if (ids.RemoveAll(id => id == source.Id) > 0 && !ids.Contains(target.Id)) ids.Add(target.Id);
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
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400,
            FOF_WANTNUKEWARNING = 0x4000; // si no cabe en la papelera, Windows pregunta antes de borrar para siempre
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + '\0', // la API exige doble terminador nulo
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_WANTNUKEWARNING,
        };
        int result = SHFileOperation(ref op);
        if (result != 0 || op.fAnyOperationsAborted)
            throw new IOException(L.T($"Could not send it to the Recycle Bin (code {result}).", $"No se pudo enviar a la papelera (código {result})."));
    }
}
