using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace OrganizadorArchivos;

/// <summary>
/// Muestra la malla de un .blend en 3D (girar, mover y acercar con el mouse).
/// La malla la exporta el Blender instalado; se usa en la vista previa y en el visor 3D.
/// </summary>
public partial class MeshView : UserControl
{
    const double StartYaw = -35, StartPitch = 22, StartDistance = 3.2;

    readonly AxisAngleRotation3D yaw = new(new Vector3D(0, 1, 0), StartYaw);
    readonly AxisAngleRotation3D pitch = new(new Vector3D(1, 0, 0), StartPitch);
    CancellationTokenSource? cts;
    List<BlendFile.MeshPart>? parts;
    Model3DGroup? solid, wire;
    bool showWire;
    Point lastMouse;
    MouseButton? dragButton;

    public MeshView()
    {
        InitializeComponent();
        var rotation = new Transform3DGroup();
        rotation.Children.Add(new RotateTransform3D(yaw));
        rotation.Children.Add(new RotateTransform3D(pitch));
        ModelHost.Transform = rotation;
        Unloaded += (_, _) => Clear();
    }

    /// <summary>Texto con cantidad de objetos, vértices y triángulos (vacío mientras carga).</summary>
    public string Info { get; private set; } = "";

    /// <summary>Se avisa cuando termina de cargar (bien o mal).</summary>
    public event EventHandler? Loaded3D;

    public bool HasModel => solid != null;

    /// <summary>Texturas que el .blend usa pero que no están en esta PC.</summary>
    public int MissingTextures { get; private set; }

    /// <summary>Carga la malla de un .blend. Cancela cualquier carga anterior.</summary>
    public async Task LoadAsync(string path, int delayMs = 0)
    {
        Clear();
        var token = (cts = new CancellationTokenSource()).Token;

        if (BlendFile.FindBlender() == null)
        {
            // Sin Blender solo se puede mostrar la miniatura que Blender guarda dentro del archivo
            try { Thumbnail.Source = BlendFile.LoadThumbnail(path); } catch { }
            if (Thumbnail.Source == null) ShowMessage(L.T("Install Blender to see the mesh in 3D.", "Instala Blender para ver la malla en 3D."));
            else Loaded3D?.Invoke(this, EventArgs.Empty);
            return;
        }
        LoadingPanel.Visibility = Visibility.Visible;
        LoadingBar.Visibility = Visibility.Visible;
        LoadingText.Text = L.T("Opening with Blender...", "Abriendo con Blender...");

        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, token); // por si el usuario está pasando rápido por la lista
            var model = await BlendFile.LoadMeshAsync(path, token);
            var loaded = model.Parts;
            if (token.IsCancellationRequested) return;
            if (loaded.Count == 0)
            {
                ShowMessage(L.T("This file has no meshes to show\n(it may only contain cameras, lights or other data).", "Este archivo no tiene mallas para mostrar\n(puede tener solo cámaras, luces u otros datos)."));
                return;
            }
            var built = await BuildSolidAsync(loaded);
            if (token.IsCancellationRequested) return;

            parts = loaded;
            solid = built;
            ModelHost.Content = Combine();
            LoadingPanel.Visibility = Visibility.Collapsed;
            Thumbnail.Source = null;
            long verts = parts.Sum(p => (long)p.Positions.Length / 3);
            long tris = parts.Sum(p => (long)p.Triangles.Length / 3);
            int textures = parts.SelectMany(p => p.Materials).Select(m => m.Texture).Where(t => t != null).Distinct().Count();
            Info = L.T($"{parts.Count} object(s) · {verts:N0} vertices · {tris:N0} triangles · {textures} texture(s)", $"{parts.Count} objeto(s) · {verts:N0} vértices · {tris:N0} triángulos · {textures} textura(s)");
            if (model.MissingTextures > 0)
                Info += L.T($" · {model.MissingTextures} not found", $" · {model.MissingTextures} sin encontrar");
            MissingTextures = model.MissingTextures;
            if (MissingTextures > 0)
            {
                NoteText.Text = MissingTextures == 1
                    ? L.T("1 texture is missing: it is not on this PC or next to the file.", "Falta 1 textura: no está en esta PC ni junto al archivo.")
                    : L.T($"{MissingTextures} textures are missing: they are not on this PC or next to the file.", $"Faltan {MissingTextures} texturas: no están en esta PC ni junto al archivo.");
                NoteText.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { ShowMessage(L.T("The model could not be shown.\n\n", "No se pudo mostrar el modelo.\n\n") + ex.Explain()); }
        Loaded3D?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Quita el modelo y cancela la carga (cierra Blender si estaba trabajando).</summary>
    public void Clear()
    {
        cts?.Cancel();
        cts = null;
        parts = null;
        solid = wire = null;
        ModelHost.Content = null;
        Thumbnail.Source = null;
        LoadingPanel.Visibility = Visibility.Collapsed;
        NoteText.Visibility = Visibility.Collapsed;
        Info = "";
        MissingTextures = 0;
        ResetView();
    }

    void ShowMessage(string text)
    {
        LoadingPanel.Visibility = Visibility.Visible;
        LoadingBar.Visibility = Visibility.Collapsed;
        LoadingText.Text = text;
        Loaded3D?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Muestra u oculta las aristas. Devuelve falso si hay demasiadas para dibujarlas.</summary>
    public async Task<bool> SetWireAsync(bool on)
    {
        showWire = on;
        if (on && wire == null && parts != null)
        {
            wire = await BuildWireAsync(parts);
            if (wire == null) { showWire = false; return false; }
        }
        ModelHost.Content = Combine();
        return true;
    }

    Model3DGroup Combine()
    {
        var g = new Model3DGroup();
        if (solid != null) g.Children.Add(solid);
        if (wire != null && showWire) g.Children.Add(wire);
        return g;
    }

    // ---------- Construcción del modelo ----------

    /// <summary>Centra el modelo y lo escala para que quepa en una esfera de radio 1. Pasa de Z-arriba (Blender) a Y-arriba (WPF).</summary>
    static Func<float[], int, Point3D> Normalizer(List<BlendFile.MeshPart> ps)
    {
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var p in ps)
            for (int i = 0; i < p.Positions.Length; i += 3)
            {
                double x = p.Positions[i], y = p.Positions[i + 1], z = p.Positions[i + 2];
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (z < minZ) minZ = z; if (z > maxZ) maxZ = z;
            }
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2, cz = (minZ + maxZ) / 2;
        double radius = Math.Sqrt(Math.Pow(maxX - minX, 2) + Math.Pow(maxY - minY, 2) + Math.Pow(maxZ - minZ, 2)) / 2;
        double s = radius > 1e-9 ? 1 / radius : 1;
        return (pos, i) => new Point3D((pos[i] - cx) * s, (pos[i + 2] - cz) * s, -(pos[i + 1] - cy) * s);
    }

    static Task<Model3DGroup> BuildSolidAsync(List<BlendFile.MeshPart> ps) => Task.Run(() =>
    {
        var map = Normalizer(ps);
        long totalTris = ps.Sum(p => (long)p.Triangles.Length / 3);
        // Caras planas y texturas (cada esquina de triángulo con su UV) si no es demasiado pesado
        bool detailed = totalTris <= 600_000;
        var group = new Model3DGroup();
        var brushes = new Dictionary<string, Brush?>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in ps)
        {
            int triCount = p.Triangles.Length / 3;
            // Un modelo 3D por cada material usado en el objeto
            foreach (var byMat in Enumerable.Range(0, triCount).GroupBy(t => p.TriangleMaterial[t]))
            {
                var mat = p.Materials[Math.Clamp(byMat.Key, 0, p.Materials.Count - 1)];
                // Las partes con textura siempre se dibujan con detalle (aunque la escena sea muy pesada)
                var brush = mat.Texture != null && p.CornerUVs != null ? TextureBrush(mat.Texture, brushes) : null;

                var mesh = new MeshGeometry3D();
                if (detailed || brush != null)
                {
                    int n3 = byMat.Count() * 3;
                    var positions = new Point3DCollection(n3);
                    var normals = new Vector3DCollection(n3);
                    var indices = new Int32Collection(n3);
                    var uvs = brush != null ? new PointCollection(n3) : null;
                    foreach (var t in byMat)
                    {
                        int k = t * 3;
                        var a = map(p.Positions, p.Triangles[k] * 3);
                        var b = map(p.Positions, p.Triangles[k + 1] * 3);
                        var c = map(p.Positions, p.Triangles[k + 2] * 3);
                        var n = Vector3D.CrossProduct(b - a, c - a);
                        if (n.LengthSquared > 0) n.Normalize();
                        int i = positions.Count;
                        positions.Add(a); positions.Add(b); positions.Add(c);
                        normals.Add(n); normals.Add(n); normals.Add(n);
                        indices.Add(i); indices.Add(i + 1); indices.Add(i + 2);
                        if (uvs != null)
                            for (int corner = 0; corner < 3; corner++)
                            {
                                // Blender: V hacia arriba desde abajo; WPF: desde arriba
                                int u = (k + corner) * 2;
                                uvs.Add(new Point(p.CornerUVs![u], 1 - p.CornerUVs[u + 1]));
                            }
                    }
                    mesh.Positions = positions;
                    mesh.Normals = normals;
                    mesh.TriangleIndices = indices;
                    if (uvs != null) mesh.TextureCoordinates = uvs;
                }
                else
                {
                    var positions = new Point3DCollection(p.Positions.Length / 3);
                    for (int i = 0; i < p.Positions.Length; i += 3) positions.Add(map(p.Positions, i));
                    var indices = new Int32Collection(byMat.Count() * 3);
                    foreach (var t in byMat) { indices.Add(p.Triangles[t * 3]); indices.Add(p.Triangles[t * 3 + 1]); indices.Add(p.Triangles[t * 3 + 2]); }
                    mesh.Positions = positions;
                    mesh.TriangleIndices = indices;
                }
                mesh.Freeze();

                var material = new MaterialGroup();
                material.Children.Add(new DiffuseMaterial(brush ?? new SolidColorBrush(mat.Color)));
                material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromRgb(30, 30, 30)), 30));
                // Como en Blender, las caras se ven igual por los dos lados (hay modelos con normales invertidas)
                var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
                model.Freeze();
                group.Children.Add(model);
            }
        }
        group.Freeze();
        return group;
    });

    /// <summary>Carga una textura (máximo 2048 px de ancho para no gastar mucha memoria) y la repite como en Blender.</summary>
    static Brush? TextureBrush(string path, Dictionary<string, Brush?> cache)
    {
        if (cache.TryGetValue(path, out var cached)) return cached;
        Brush? result = null;
        try
        {
            int width;
            using (var s = File.OpenRead(path))
                width = BitmapFrame.Create(s, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).PixelWidth;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            if (width > 2048) bmp.DecodePixelWidth = 2048;
            bmp.EndInit();
            bmp.Freeze();

            var brush = new ImageBrush(bmp)
            {
                TileMode = TileMode.Tile,               // UV fuera de 0..1 repite la imagen
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 1),
                Stretch = Stretch.Fill,
            };
            brush.Freeze();
            result = brush;
        }
        catch { /* textura dañada o formato que Windows no lee: se usa el color */ }
        cache[path] = result;
        return result;
    }

    /// <summary>Aristas de la malla como barritas finas (WPF no dibuja líneas en 3D).</summary>
    static Task<Model3DGroup?> BuildWireAsync(List<BlendFile.MeshPart> ps) => Task.Run(() =>
    {
        long totalEdges = ps.Sum(p => (long)p.Edges.Length / 2);
        if (totalEdges > 250_000) return null;

        var map = Normalizer(ps);
        const double w = 0.0022;
        var positions = new Point3DCollection();
        var indices = new Int32Collection();

        void Quad(Point3D a, Point3D b, Vector3D off)
        {
            int i = positions.Count;
            positions.Add(a - off); positions.Add(a + off); positions.Add(b + off); positions.Add(b - off);
            indices.Add(i); indices.Add(i + 1); indices.Add(i + 2);
            indices.Add(i); indices.Add(i + 2); indices.Add(i + 3);
        }

        foreach (var p in ps)
            for (int e = 0; e < p.Edges.Length; e += 2)
            {
                var a = map(p.Positions, p.Edges[e] * 3);
                var b = map(p.Positions, p.Edges[e + 1] * 3);
                var d = b - a;
                if (d.LengthSquared < 1e-14) continue;
                var helper = Math.Abs(d.Y) < 0.9 * d.Length ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0);
                var u = Vector3D.CrossProduct(d, helper); u.Normalize();
                var v = Vector3D.CrossProduct(d, u); v.Normalize();
                Quad(a, b, u * w);
                Quad(a, b, v * w);
            }

        var mesh = new MeshGeometry3D { Positions = positions, TriangleIndices = indices };
        mesh.Freeze();
        var mat = new MaterialGroup();
        mat.Children.Add(new DiffuseMaterial(Brushes.Black));
        mat.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(20, 20, 20))));
        var model = new GeometryModel3D(mesh, mat) { BackMaterial = mat };
        model.Freeze();
        var g = new Model3DGroup();
        g.Children.Add(model);
        g.Freeze();
        return (Model3DGroup?)g;
    });

    // ---------- Mouse ----------

    public void ResetView()
    {
        yaw.Angle = StartYaw;
        pitch.Angle = StartPitch;
        Camera.Position = new Point3D(0, 0, StartDistance);
    }

    void Surface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 2) { ResetView(); e.Handled = true; return; }
        dragButton = e.ChangedButton;
        lastMouse = e.GetPosition(Surface);
        Surface.CaptureMouse();
        e.Handled = true;
    }

    void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (dragButton == null) return;
        var pos = e.GetPosition(Surface);
        var d = pos - lastMouse;
        lastMouse = pos;

        if (dragButton == MouseButton.Left)
        {
            yaw.Angle += d.X * 0.4;
            pitch.Angle = Math.Clamp(pitch.Angle + d.Y * 0.4, -89, 89);
        }
        else
        {
            // Mover (pan): proporcional a la distancia para que se sienta igual de cerca o de lejos
            double k = Camera.Position.Z * 0.6 / Math.Max(ActualHeight, 100);
            Camera.Position = new Point3D(Camera.Position.X - d.X * k, Camera.Position.Y + d.Y * k, Camera.Position.Z);
        }
    }

    void Surface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        dragButton = null;
        Surface.ReleaseMouseCapture();
        e.Handled = true;
    }

    void Surface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        double z = Math.Clamp(Camera.Position.Z * (e.Delta > 0 ? 0.88 : 1.14), 0.15, 30);
        Camera.Position = new Point3D(Camera.Position.X, Camera.Position.Y, z);
        e.Handled = true;
    }
}
