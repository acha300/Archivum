using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace OrganizadorArchivos;

/// <summary>
/// Lee archivos de Blender (.blend):
///  - la miniatura que Blender guarda dentro del archivo (rápido, no necesita Blender), y
///  - la malla 3D, usando el Blender instalado en segundo plano (para el visor 3D).
/// </summary>
public static class BlendFile
{
    public static bool IsBlend(string path) => Path.GetExtension(path).Equals(".blend", StringComparison.OrdinalIgnoreCase);

    // ---------- Miniatura guardada dentro del .blend ----------

    /// <summary>Devuelve la miniatura del archivo, o null si no tiene.</summary>
    public static BitmapSource? LoadThumbnail(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var stream = OpenDecompressed(file);
        var r = new BinaryReader(stream);

        if (Encoding.ASCII.GetString(r.ReadBytes(7)) != "BLENDER") return null;

        // Encabezado viejo: "BLENDER_v404" (12 bytes). Nuevo (Blender 5): "BLENDER17-01v0503" (17 bytes).
        bool large;
        int pointerSize;
        char endian;
        var c = (char)r.ReadByte();
        if (c is '_' or '-')
        {
            large = false;
            pointerSize = c == '_' ? 4 : 8;
            endian = (char)r.ReadByte();
            r.ReadBytes(3);
        }
        else
        {
            var headerSize = int.Parse(new string(new[] { c, (char)r.ReadByte() }));
            var rest = Encoding.ASCII.GetString(r.ReadBytes(headerSize - 9)); // "-01v0503"
            large = true;
            pointerSize = 8;
            endian = rest.Length > 3 ? rest[3] : 'v';
        }
        if (endian != 'v') return null; // big-endian: archivos muy antiguos de Mac PowerPC

        // La miniatura (bloque "TEST") se guarda al principio, antes de los datos de la escena
        for (int i = 0; i < 64; i++)
        {
            var code = Encoding.ASCII.GetString(r.ReadBytes(4)).TrimEnd('\0');
            long len;
            if (large)
            {
                r.ReadInt32();          // índice SDNA
                r.ReadUInt64();         // puntero viejo
                len = r.ReadInt64();
                r.ReadInt64();          // cantidad
            }
            else
            {
                len = r.ReadInt32();
                r.ReadBytes(pointerSize); // puntero viejo
                r.ReadInt32();            // índice SDNA
                r.ReadInt32();            // cantidad
            }

            if (code == "TEST") return ReadThumbnail(r, len);
            if (code is "GLOB" or "DNA1" or "ENDB" or "" || len < 0) return null;
            Skip(stream, len);
        }
        return null;
    }

    static BitmapSource? ReadThumbnail(BinaryReader r, long len)
    {
        int w = r.ReadInt32(), h = r.ReadInt32();
        if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || len < 8 + (long)w * h * 4) return null;
        var rgba = r.ReadBytes(w * h * 4);

        // Blender guarda RGBA de abajo hacia arriba; WPF quiere BGRA de arriba hacia abajo
        var bgra = new byte[rgba.Length];
        int stride = w * 4;
        for (int y = 0; y < h; y++)
        {
            int src = (h - 1 - y) * stride, dst = y * stride;
            for (int x = 0; x < stride; x += 4)
            {
                bgra[dst + x] = rgba[src + x + 2];
                bgra[dst + x + 1] = rgba[src + x + 1];
                bgra[dst + x + 2] = rgba[src + x];
                bgra[dst + x + 3] = rgba[src + x + 3];
            }
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, stride);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Los .blend pueden estar sin comprimir, en gzip (Blender viejo) o en zstd (Blender 3 en adelante).</summary>
    static Stream OpenDecompressed(FileStream file)
    {
        var magic = new byte[4];
        int n = file.Read(magic, 0, 4);
        file.Position = 0;
        if (n >= 2 && magic[0] == 0x1F && magic[1] == 0x8B) return new GZipStream(file, CompressionMode.Decompress, leaveOpen: true);
        if (n == 4 && magic[0] == 0x28 && magic[1] == 0xB5 && magic[2] == 0x2F && magic[3] == 0xFD)
            return new ZstdSharp.DecompressionStream(file, leaveOpen: true);
        return new BufferedStream(file, 65536);
    }

    static void Skip(Stream s, long count)
    {
        if (s.CanSeek) { s.Seek(count, SeekOrigin.Current); return; }
        var buf = new byte[81920];
        while (count > 0)
        {
            int read = s.Read(buf, 0, (int)Math.Min(buf.Length, count));
            if (read <= 0) throw new EndOfStreamException();
            count -= read;
        }
    }

    // ---------- Blender instalado ----------

    static string? blenderPath;
    static bool searched;

    /// <summary>Ruta de blender.exe, o null si no se encontró.</summary>
    public static string? FindBlender()
    {
        if (searched) return blenderPath;
        searched = true;
        blenderPath = Candidates().FirstOrDefault(File.Exists);
        return blenderPath;
    }

    static IEnumerable<string> Candidates()
    {
        // Programa asociado a los .blend
        string? assoc = null;
        try
        {
            var progId = Registry.ClassesRoot.OpenSubKey(".blend")?.GetValue("") as string ?? "blendfile";
            assoc = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command")?.GetValue("") as string;
        }
        catch { }
        if (!string.IsNullOrEmpty(assoc))
        {
            var exe = assoc.StartsWith('"') ? assoc.Split('"')[1] : assoc.Split(' ')[0];
            yield return exe;
        }

        // Instalador oficial (se prueba la versión más nueva primero)
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                   Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") })
        {
            var foundation = Path.Combine(pf, "Blender Foundation");
            if (!Directory.Exists(foundation)) continue;
            foreach (var dir in Directory.GetDirectories(foundation).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                yield return Path.Combine(dir, "blender.exe");
        }

        // Steam
        string? steam = null;
        try { steam = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string; } catch { }
        if (steam != null) yield return Path.Combine(steam.Replace('/', '\\'), @"steamapps\common\Blender\blender.exe");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Steam\steamapps\common\Blender\blender.exe");

        // En el PATH
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            yield return Path.Combine(dir.Trim(), "blender.exe");
    }

    // ---------- Malla 3D (exportada por Blender) ----------

    /// <summary>Material: color base y, si tiene, la imagen de textura (ruta completa).</summary>
    public record MeshMaterial(Color Color, string? Texture);

    /// <summary>
    /// Un objeto del modelo (coordenadas de Blender, Z hacia arriba): vértices, triángulos, aristas,
    /// material de cada triángulo y coordenadas UV de cada esquina de triángulo (u,v por esquina).
    /// </summary>
    public record MeshPart(List<MeshMaterial> Materials, float[] Positions, int[] Triangles, int[] Edges,
        int[] TriangleMaterial, float[]? CornerUVs);

    /// <summary>Todo el modelo, y cuántas texturas no se encontraron.</summary>
    public record MeshModel(List<MeshPart> Parts, int MissingTextures);

    /// <summary>Script que corre dentro de Blender: guarda todas las mallas visibles, ya con modificadores, en un archivo binario.</summary>
    const string ExportScript = """
import bpy, sys, struct, os
import numpy as np
args = sys.argv[sys.argv.index('--') + 1:]
out, texdir = args[0], args[1]
os.makedirs(texdir, exist_ok=True)
blend_dir = os.path.dirname(bpy.data.filepath)

# ---- Texturas que no están en su ruta original: buscarlas cerca del .blend ----
file_index = None
def build_index():
    idx = {}
    seen = 0
    for root, maxdepth in ((blend_dir, 5), (os.path.dirname(blend_dir), 2)):
        if not root or not os.path.isdir(root):
            continue
        for dirpath, dirs, files in os.walk(root):
            depth = dirpath[len(root):].count(os.sep)
            if depth >= maxdepth:
                dirs[:] = []
            for f in files:
                idx.setdefault(f.lower(), set()).add(os.path.join(dirpath, f))
            seen += len(files)
            if seen > 60000:
                return idx
    return idx

def find_missing(orig):
    global file_index
    name = os.path.basename(orig.replace('/', os.sep)).lower()
    if not name:
        return None
    if file_index is None:
        file_index = build_index()
    cands = file_index.get(name)
    if not cands:
        return None
    want = [p.lower() for p in orig.replace('/', os.sep).split(os.sep)]
    def score(c):  # cuántas carpetas finales coinciden con la ruta original
        have = [p.lower() for p in c.split(os.sep)]
        s = 0
        while s < min(len(have), len(want)) and have[-1 - s] == want[-1 - s]:
            s += 1
        return s
    return max(sorted(cands), key=score)

exported = {}
missing = set()
def export_image(img):
    if img.name in exported:
        return exported[img.name]
    result = ''
    try:
        if img.source in {'FILE', 'SEQUENCE', 'TILED'} and not img.packed_file:
            path = bpy.path.abspath(img.filepath)
            if not os.path.isfile(path):
                found = find_missing(img.filepath)
                if found:
                    img.filepath = found
                    img.reload()
        if img.size[0] > 0 and img.size[1] > 0:
            name = 'tex%d.png' % len(exported)
            try:
                img.file_format = 'PNG'
            except Exception:
                pass
            img.save(filepath=os.path.join(texdir, name), save_copy=True)
            result = name
        else:
            missing.add(img.name)
    except Exception as e:
        print('textura', img.name, e)
        missing.add(img.name)
    exported[img.name] = result
    return result

def avg_color(img):
    # Color promedio de la imagen, en espacio lineal (como los colores de Blender)
    try:
        px = np.empty(len(img.pixels), 'f4'); img.pixels.foreach_get(px)
        rgb = px.reshape(-1, 4)[::7, :3].mean(axis=0)
        if not img.is_float:  # las imágenes normales guardan sRGB
            rgb = np.where(rgb <= 0.04045, rgb / 12.92, ((rgb + 0.055) / 1.055) ** 2.4)
        return tuple(float(c) for c in rgb)
    except Exception:
        return (0.8, 0.8, 0.8)

def plain_uv(img_node):
    # ¿La imagen usa el mapa UV tal cual? (sin conectar, o UV -> Mapping sin cambios)
    sock = img_node.inputs[0]
    for _ in range(8):
        if not sock.is_linked:
            return True
        link = sock.links[0]
        n = link.from_node
        if n.type == 'REROUTE':
            sock = n.inputs[0]
        elif n.type == 'MAPPING':
            try:
                same = all(abs(v) < 1e-6 for v in n.inputs['Location'].default_value) \
                    and all(abs(v) < 1e-6 for v in n.inputs['Rotation'].default_value) \
                    and all(abs(v - 1) < 1e-6 for v in n.inputs['Scale'].default_value)
            except Exception:
                same = False
            if not same:
                return False
            sock = n.inputs[0]
        elif n.type == 'TEX_COORD':
            return link.from_socket.name == 'UV'
        elif n.type == 'UVMAP':
            return True
        else:
            return False
    return False

def find_image(node, depth=0):
    # Sigue las conexiones hacia atrás (p. ej. Imagen -> Mix -> Base Color) hasta encontrar una imagen
    if node.type == 'TEX_IMAGE' and node.image is not None:
        return node
    if depth > 5:
        return None
    for i in node.inputs:
        if i.is_linked:
            found = find_image(i.links[0].from_node, depth + 1)
            if found is not None:
                return found
    return None

mat_cache = {}
procedural = set()  # materiales cuyo color sale de nodos (ruido, ondas...) y no de una imagen
def mat_info(mat):
    if mat is None:
        return ((0.75, 0.75, 0.78), '')
    if mat.name in mat_cache:
        return mat_cache[mat.name]
    col, tex = tuple(mat.diffuse_color[:3]), ''
    try:
        out_node = next((n for n in mat.node_tree.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output), None)
        bsdf = None
        if out_node and out_node.inputs[0].is_linked:
            bsdf = out_node.inputs[0].links[0].from_node
        if bsdf is None or bsdf.type != 'BSDF_PRINCIPLED':
            bsdf = next((n for n in mat.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), bsdf)
        if bsdf is not None:
            inp = bsdf.inputs[0]  # Base Color / Color
            if hasattr(inp, 'default_value') and len(inp.default_value) >= 3:
                col = tuple(inp.default_value[:3])
            # Solo el nodo conectado a Base Color (no las imágenes de rugosidad, normales, etc.)
            img_node = find_image(inp.links[0].from_node) if inp.is_linked else None
            direct = img_node is not None and inp.links[0].from_node == img_node
            if img_node is not None and direct and plain_uv(img_node):
                tex = export_image(img_node.image)
                if tex:
                    col = avg_color(img_node.image)  # se usa en las partes sin mapa UV
            elif inp.is_linked:
                # Mezclas, colores calculados o coordenadas que no son UV: se hornea.
                # (Si la imagen no está en esta PC no se hornea: saldría rosa, el color de "falta textura".)
                if img_node is None or export_image(img_node.image):
                    procedural.add(mat.name)
    except Exception as e:
        print('material', mat.name, e)
    mat_cache[mat.name] = (col, tex)
    return col, tex

# ---- Materiales procedurales: Blender "hornea" (bake) su color a una imagen ----
def bake_procedural():
    scene = bpy.context.scene
    todo = []
    for ob in scene.objects:
        try:
            if ob.type != 'MESH' or not ob.visible_get() or not ob.data.uv_layers:
                continue
        except Exception:
            continue
        slots = []
        for i, s in enumerate(ob.material_slots):
            if s.material is not None:
                mat_info(s.material)  # decide si es procedural
                if s.material.name in procedural:
                    slots.append(i)
        if slots:
            todo.append((ob, slots))
    if not todo:
        return {}
    todo = todo[:12]
    try:
        scene.render.engine = 'CYCLES'
        scene.cycles.device = 'CPU'
        scene.cycles.samples = 1
    except Exception as e:
        print('bake: sin Cycles', e)
        return {}
    res = 1024 if len(todo) <= 4 else 512
    # Todos los objetos se hornean de una sola vez (mucho más rápido). Cada objeto recibe su propia
    # copia del material, para que cada uno escriba en su propia imagen. (El .blend no se guarda.)
    images = {}
    try:
        for o in bpy.context.view_layer.objects:
            o.select_set(False)
    except Exception:
        pass
    for ob, slots in todo:
        try:
            img = bpy.data.images.new('bake_' + ob.name, res, res, alpha=False)
            for i in slots:
                mat = ob.material_slots[i].material.copy()
                ob.material_slots[i].material = mat
                nt = mat.node_tree
                # Se hornea solo el color base: lo que llega a "Base Color" pasa por un nodo Emission
                bsdf = next(n for n in nt.nodes if n.type == 'BSDF_PRINCIPLED')
                src = bsdf.inputs[0].links[0].from_socket
                out_node = next((n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output),
                                next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL'))
                emit = nt.nodes.new('ShaderNodeEmission')
                nt.links.new(src, emit.inputs[0])
                nt.links.new(emit.outputs[0], out_node.inputs[0])
                for inp_out in out_node.inputs[1:]:  # sin desplazamiento ni volumen: solo el color
                    for l in list(inp_out.links):
                        nt.links.remove(l)
                n = nt.nodes.new('ShaderNodeTexImage')
                n.image = img
                for x in nt.nodes:
                    x.select = False
                n.select = True
                nt.nodes.active = n
            ob.select_set(True)
            bpy.context.view_layer.objects.active = ob
            images[ob.name] = (img, set(slots))
        except Exception as e:
            print('bake prep', ob.name, e)
    if not images:
        return {}
    # Para hornear el color no hace falta el resto de la escena: se oculta del render (mucho más rápido)
    hidden = []
    for o in scene.objects:
        if o.name not in images and not o.hide_render:
            try:
                o.hide_render = True
                hidden.append(o)
            except Exception:
                pass
    try:
        bpy.ops.object.bake(type='EMIT', margin=4, use_clear=True)
    except Exception as e:
        print('bake', e)
        return {}
    finally:
        for o in hidden:
            o.hide_render = False
    result = {}
    for name_ob, (img, slots) in images.items():
        name = 'bake%d.png' % len(result)
        try:
            img.filepath_raw = os.path.join(texdir, name)
            img.file_format = 'PNG'
            img.save()
            result[name_ob] = (name, slots, avg_color(img))
        except Exception as e:
            print('bake save', name_ob, e)
    return result

baked = bake_procedural()

dg = bpy.context.evaluated_depsgraph_get()
parts = []
total = 0
LIMIT = 1500000
def add_instance(inst):
    global total
    ob = inst.object
    if ob.type not in {'MESH', 'CURVE', 'SURFACE', 'META', 'FONT'}:
        return
    try:
        me = ob.to_mesh()
    except Exception:
        return
    if me is None:
        return
    me.calc_loop_triangles()
    nv, nt = len(me.vertices), len(me.loop_triangles)
    if nv and nt:
        co = np.empty(nv * 3, 'f4'); me.vertices.foreach_get('co', co)
        co = co.reshape(-1, 3)
        m = np.array(inst.matrix_world, 'f4')
        co = (co @ m[:3, :3].T + m[:3, 3]).astype('f4')
        tri = np.empty(nt * 3, 'i4'); me.loop_triangles.foreach_get('vertices', tri)
        loops = np.empty(nt * 3, 'i4'); me.loop_triangles.foreach_get('loops', loops)
        if np.linalg.det(m[:3, :3]) < 0:  # objeto espejado (escala negativa): invertir el orden
            tri = np.ascontiguousarray(tri.reshape(-1, 3)[:, ::-1]).reshape(-1)
            loops = np.ascontiguousarray(loops.reshape(-1, 3)[:, ::-1]).reshape(-1)
        ed = np.empty(len(me.edges) * 2, 'i4'); me.edges.foreach_get('vertices', ed)
        mi = np.empty(nt, 'i4'); me.loop_triangles.foreach_get('material_index', mi)
        slots = [s.material for s in ob.material_slots] or list(me.materials) or [None]
        mats = [mat_info(mt) for mt in slots]
        bk = baked.get(ob.original.name if ob.original else ob.name)
        if bk:
            mats = [(bk[2], bk[0]) if i in bk[1] else mt for i, mt in enumerate(mats)]
        mi = np.clip(mi, 0, len(mats) - 1).astype('i4')
        uv = None
        # El mapa UV que usan las texturas al renderizar (o el activo, o el primero)
        uvl = next((u for u in me.uv_layers if u.active_render), None) or me.uv_layers.active \
              or (me.uv_layers[0] if len(me.uv_layers) else None)
        if uvl is not None and len(me.loops):
            allu = np.empty(len(me.loops) * 2, 'f4'); uvl.data.foreach_get('uv', allu)
            uv = np.ascontiguousarray(allu.reshape(-1, 2)[loops]).astype('f4')
        parts.append((mats, co, tri, ed, mi, uv))
        total += nt
    ob.to_mesh_clear()

# Primero los objetos "de verdad" y después las copias (partículas, instancias de colección...),
# así, si la escena es enorme y se llega al límite, lo que falta son copias repetidas.
for instances_pass in (False, True):
    for inst in dg.object_instances:
        if total > LIMIT:
            break
        if inst.is_instance == instances_pass:
            add_instance(inst)
with open(out, 'wb') as f:
    f.write(struct.pack('<2i', len(parts), len(missing)))
    for mats, co, tri, ed, mi, uv in parts:
        f.write(struct.pack('<i', len(mats)))
        for col, tex in mats:
            b = tex.encode('utf-8')
            f.write(struct.pack('<3fi', *col, len(b))); f.write(b)
        f.write(struct.pack('<4i', len(co), len(tri) // 3, len(ed) // 2, 0 if uv is None else 1))
        f.write(co.tobytes()); f.write(tri.tobytes()); f.write(ed.tobytes()); f.write(mi.tobytes())
        if uv is not None:
            f.write(uv.tobytes())
""";

    /// <summary>
    /// Para modelos que no son .blend (glb, fbx, obj...): empieza con una escena vacía e importa el archivo.
    /// Después corre el mismo script de exportación que los .blend.
    /// </summary>
    const string ImportScript = """
import bpy, sys, os
args = sys.argv[sys.argv.index('--') + 1:]
src = args[2]
bpy.ops.wm.read_factory_settings(use_empty=True)
ext = os.path.splitext(src)[1].lower()
ops = {
    '.glb': ['import_scene.gltf'], '.gltf': ['import_scene.gltf'],
    '.fbx': ['import_scene.fbx'],
    '.obj': ['wm.obj_import', 'import_scene.obj'],
    '.stl': ['wm.stl_import', 'import_mesh.stl'],
    '.ply': ['wm.ply_import', 'import_mesh.ply'],
    '.dae': ['wm.collada_import'],
    '.3ds': ['import_scene.max3ds', 'import_scene.autodesk_3ds'],
    '.usd': ['wm.usd_import'], '.usda': ['wm.usd_import'], '.usdc': ['wm.usd_import'], '.usdz': ['wm.usd_import'],
    '.abc': ['wm.alembic_import'],
    '.x3d': ['import_scene.x3d'], '.wrl': ['import_scene.x3d'],
}.get(ext, [])
errors = []
for name in ops:
    mod, op = name.split('.')
    try:
        getattr(getattr(bpy.ops, mod), op)(filepath=src)
        break
    except Exception as e:
        errors.append(f'{name}: {e}')
else:
    print('Esta versión de Blender no puede importar ' + ext, file=sys.stderr)
    print('\n'.join(errors), file=sys.stderr)
    sys.exit(1)
""";

    /// <summary>Junto al programa (carpeta «cache»), nunca en la carpeta de archivos del usuario.</summary>
    static string CacheDir => PreviewCache.Dir("mallas");

    /// <summary>Exporta la malla con Blender (o la toma del caché si el archivo no cambió).</summary>
    public static async Task<MeshModel> LoadMeshAsync(string blendPath, CancellationToken ct)
    {
        var blender = FindBlender() ?? throw new InvalidOperationException(L.T("Blender is not installed.", "No se encontró Blender instalado."));
        var info = new FileInfo(blendPath);
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
            $"v4|{info.FullName.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")));
        Directory.CreateDirectory(CacheDir);
        var cached = Path.Combine(CacheDir, key + ".bin");
        var texDir = Path.Combine(CacheDir, key);

        if (!File.Exists(cached))
        {
            var script = Path.Combine(CacheDir, "exportar.py");
            await File.WriteAllTextAsync(script, ExportScript, ct);
            var importScript = Path.Combine(CacheDir, "importar.py");
            await File.WriteAllTextAsync(importScript, ImportScript, ct);
            var tmp = cached + ".tmp";

            var psi = new ProcessStartInfo(blender)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            // -b: sin ventana. --disable-autoexec: no ejecutar scripts que vengan dentro del .blend.
            // Otros formatos (glb, fbx...): primero se importan a una escena vacía
            var args = IsBlend(blendPath)
                ? new[] { "-b", "--factory-startup", "--disable-autoexec", blendPath, "--python", script, "--", tmp, texDir }
                : new[] { "-b", "--factory-startup", "--disable-autoexec", "--python", importScript, "--python", script, "--", tmp, texDir, blendPath };
            foreach (var a in args)
                psi.ArgumentList.Add(a);

            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(4)); // hornear materiales procedurales puede tardar
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                throw new TimeoutException(L.T("Blender took too long to open the file.", "Blender tardó demasiado en abrir el archivo."));
            }

            if (!File.Exists(tmp))
            {
                var log = (await stderr + "\n" + await stdout).Trim();
                var last = string.Join("\n", log.Split('\n').TakeLast(6));
                throw new IOException(L.T("Blender could not read the file.\n\n", "Blender no pudo leer el archivo.\n\n") + last);
            }
            File.Move(tmp, cached, overwrite: true);
        }

        return await Task.Run(() => ReadMesh(cached, texDir), ct);
    }

    static MeshModel ReadMesh(string path, string texDir)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        int count = r.ReadInt32(), missing = r.ReadInt32();
        var parts = new List<MeshPart>(count);

        T[] ReadArray<T>(int n) where T : struct
        {
            var a = new T[n];
            int bytes = n * System.Runtime.InteropServices.Marshal.SizeOf<T>();
            Buffer.BlockCopy(r.ReadBytes(bytes), 0, a, 0, bytes);
            return a;
        }

        for (int i = 0; i < count; i++)
        {
            int nm = r.ReadInt32();
            var mats = new List<MeshMaterial>(nm);
            for (int m = 0; m < nm; m++)
            {
                float cr = r.ReadSingle(), cg = r.ReadSingle(), cb = r.ReadSingle();
                var tex = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                var texPath = tex.Length > 0 ? Path.Combine(texDir, tex) : null;
                if (texPath != null && !File.Exists(texPath)) texPath = null;
                mats.Add(new MeshMaterial(Color.FromRgb(ToSrgb(cr), ToSrgb(cg), ToSrgb(cb)), texPath));
            }
            int nv = r.ReadInt32(), nt = r.ReadInt32(), ne = r.ReadInt32(), hasUv = r.ReadInt32();
            var pos = ReadArray<float>(nv * 3);
            var tri = ReadArray<int>(nt * 3);
            var edges = ReadArray<int>(ne * 2);
            var matIdx = ReadArray<int>(nt);
            var uv = hasUv != 0 ? ReadArray<float>(nt * 6) : null;
            parts.Add(new MeshPart(mats, pos, tri, edges, matIdx, uv));
        }
        return new MeshModel(parts, missing);
    }

    /// <summary>Blender guarda los colores en espacio lineal; la pantalla usa sRGB.</summary>
    static byte ToSrgb(float c)
    {
        c = Math.Clamp(c, 0, 1);
        double s = c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
        return (byte)Math.Round(s * 255);
    }
}
