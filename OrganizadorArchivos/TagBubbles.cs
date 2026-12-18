using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>
/// Burbujas de etiquetas con física sencilla: todas tienden al centro, chocan entre sí y se pueden
/// arrastrar y lanzar con el mouse. El tamaño depende de cuántos elementos tiene cada etiqueta.
/// </summary>
public class TagBubbles : FrameworkElement
{
    sealed class Bubble
    {
        public required FileTag Tag;
        public Point P;
        public Vector V;
        public double R;        // radio actual (se anima)
        public double TargetR;  // radio según la cantidad de elementos
        public int Count;
        public bool Entering;   // viene cayendo desde arriba: todavía no choca con el borde de arriba
    }

    readonly List<Bubble> bubbles = new();
    readonly Random rnd = new();
    readonly Stopwatch clock = new();
    List<(FileTag Tag, int Count)>? pending;
    bool pendingFall;
    bool initialized;
    bool running;
    double lastTime;
    double quietTime;

    // Arrastre
    Bubble? dragged;
    Vector dragOffset;
    Point dragStart;
    Point lastMouse;
    double lastMouseTime;
    bool dragMoved;
    Bubble? hovered;

    /// <summary>Clic en una burbuja (o null si fue en el fondo).</summary>
    public event Action<FileTag?>? BubbleClicked;
    /// <summary>Doble clic en una burbuja.</summary>
    public event Action<FileTag>? BubbleDoubleClicked;

    FileTag? highlight;
    /// <summary>Etiqueta marcada (se dibuja con un anillo).</summary>
    public FileTag? Highlight
    {
        get => highlight;
        set { highlight = value; InvalidateVisual(); }
    }

    bool pieMode;
    double pieProgress = 1;
    /// <summary>true = diagrama de pastel; false = burbujas.</summary>
    public bool PieMode
    {
        get => pieMode;
        set
        {
            if (pieMode == value) return;
            pieMode = value;
            dragged = null;
            hovered = null;
            hoveredSlice = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
            pieProgress = value ? 0 : 1; // el pastel se dibuja girando
            Wake();
            InvalidateVisual();
        }
    }

    public TagBubbles()
    {
        ClipToBounds = true;
        Focusable = false;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { if (pieMode) pieProgress = 0; Wake(); }
            else Stop();
        };
    }

    /// <summary>
    /// Actualiza las etiquetas. Las que no estaban se agregan: si <paramref name="newOnesFall"/> caen desde
    /// arriba (se crearon mientras el panel estaba cerrado); si no, aparecen creciendo cerca del centro.
    /// </summary>
    public void SetTags(IEnumerable<(FileTag Tag, int Count)> items, bool newOnesFall)
    {
        var list = items.ToList();
        if (ActualWidth < 10 || ActualHeight < 10)
        {
            pending = list;
            pendingFall = pendingFall || newOnesFall;
            return;
        }
        Apply(list, newOnesFall);
    }

    /// <summary>Borra todas las burbujas (al cambiar de biblioteca).</summary>
    public void Clear()
    {
        bubbles.Clear();
        dragged = hovered = null;
        pending = null;
        initialized = false;
        InvalidateVisual();
    }

    void Apply(List<(FileTag Tag, int Count)> items, bool fall)
    {
        var byId = items.ToDictionary(i => i.Tag.Id);
        bubbles.RemoveAll(b => !byId.ContainsKey(b.Tag.Id));
        if (dragged != null && !bubbles.Contains(dragged)) dragged = null;
        if (hovered != null && !bubbles.Contains(hovered)) hovered = null;

        var c = Center;
        bool first = !initialized;
        int added = 0;
        foreach (var (tag, count) in items)
        {
            var b = bubbles.FirstOrDefault(x => x.Tag.Id == tag.Id);
            if (b != null) { b.Tag = tag; b.Count = count; continue; }

            b = new Bubble { Tag = tag, Count = count };
            if (first)
            {
                // Primera vez: ya están amontonadas alrededor del centro
                double ang = added * 2.39996; // ángulo áureo
                double dist = 18 * Math.Sqrt(added + 1);
                b.P = c + new Vector(Math.Cos(ang) * dist, Math.Sin(ang) * dist);
            }
            else if (fall)
            {
                // Creada desde otra parte: cae desde arriba y se junta con las demás
                b.P = new Point(ActualWidth * (0.2 + 0.6 * rnd.NextDouble()), -60 - added * 90);
                b.V = new Vector((rnd.NextDouble() - 0.5) * 60, 260);
                b.Entering = true;
            }
            else
            {
                // Creada aquí mismo: aparece creciendo cerca del centro
                b.P = c + new Vector((rnd.NextDouble() - 0.5) * 40, (rnd.NextDouble() - 0.5) * 40);
                b.R = 1;
            }
            bubbles.Add(b);
            added++;
        }
        initialized = true;
        UpdateTargetRadii();
        foreach (var b in bubbles)
            if (b.R <= 0 || first) b.R = b.TargetR;
        Wake();
    }

    Point Center => new(ActualWidth / 2, ActualHeight / 2);

    /// <summary>Radio según los elementos, ajustado para que todas quepan en el panel.</summary>
    void UpdateTargetRadii()
    {
        if (bubbles.Count == 0) return;
        double area = ActualWidth * ActualHeight;
        double sum = bubbles.Sum(b => Math.Pow(Raw(b.Count), 2) * Math.PI);
        double scale = Math.Min(1.5, Math.Sqrt(area * 0.32 / Math.Max(sum, 1)));
        // Que el grupo (más o menos redondo) quepa entero a lo alto y a lo ancho; si no, al girar
        // chocaría con los bordes y se quedaría trabado
        double minSide = Math.Min(ActualWidth, ActualHeight);
        scale = Math.Min(scale, 0.45 * minSide * Math.Sqrt(0.72 * Math.PI / Math.Max(sum, 1)));
        double maxR = Math.Max(20, Math.Min(ActualWidth, ActualHeight) * 0.38);
        foreach (var b in bubbles)
            b.TargetR = Math.Clamp(Raw(b.Count) * scale, 24, maxR);

        static double Raw(int count) => 26 + 13 * Math.Sqrt(count);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        if (ActualWidth < 10 || ActualHeight < 10) return;
        if (pending != null)
        {
            var p = pending; pending = null;
            bool f = pendingFall; pendingFall = false;
            Apply(p, f);
        }
        else
        {
            UpdateTargetRadii();
            Wake();
        }
    }

    // ---------- Animación ----------

    void Wake()
    {
        quietTime = 0;
        if (running || !IsVisible) return;
        running = true;
        clock.Restart();
        lastTime = 0;
        CompositionTarget.Rendering += OnFrame;
    }

    void Stop()
    {
        if (!running) return;
        running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double now = clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - lastTime, 0, 1 / 30.0);
        lastTime = now;
        if (dt <= 0) return;

        if (pieMode)
        {
            pieProgress = Math.Min(1, pieProgress + dt / 0.7);
            InvalidateVisual();
            if (pieProgress >= 1) Stop();
            return;
        }

        Step(dt);
        InvalidateVisual();

        // Cuando todo está quieto se deja de animar (no gasta CPU)
        bool calm = dragged == null && bubbles.All(b => b.V.Length < 3 && Math.Abs(b.R - b.TargetR) < 0.3 && !b.Entering);
        quietTime = calm ? quietTime + dt : 0;
        // (en burbujas siguen balanceándose, así que la animación no se detiene)
    }

    void Step(double dt)
    {
        double w = ActualWidth, h = ActualHeight;
        var c = Center;
        double damp = Math.Exp(-2.6 * dt);

        foreach (var b in bubbles)
        {
            b.R += (b.TargetR - b.R) * Math.Min(1, dt * 7);
            if (b == dragged) continue;
            // Atracción hacia el centro (como un resorte suave)
            var d = c - b.P;
            b.V += d * (3.2 * dt);
            b.V *= damp;
            b.P += b.V * dt;
            if (b.Entering && b.P.Y - b.R > 0) b.Entering = false;
        }

        // Choques entre burbujas (varias pasadas para que no se encimen)
        for (int iter = 0; iter < 4; iter++)
        {
            for (int i = 0; i < bubbles.Count; i++)
            for (int j = i + 1; j < bubbles.Count; j++)
            {
                var a = bubbles[i]; var b = bubbles[j];
                var delta = b.P - a.P;
                double dist = delta.Length;
                double min = a.R + b.R + 2;
                if (dist >= min) continue;
                if (dist < 0.01) { delta = new Vector(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5); dist = delta.Length; }
                var n = delta / dist;
                double wa = a == dragged ? 0 : 1 / (a.R * a.R);
                double wb = b == dragged ? 0 : 1 / (b.R * b.R);
                double wsum = wa + wb;
                if (wsum <= 0) continue;
                double overlap = min - dist;
                a.P -= n * (overlap * wa / wsum);
                b.P += n * (overlap * wb / wsum);

                double vrel = Vector.Multiply(b.V - a.V, n);
                if (vrel < 0)
                {
                    double imp = -(1 + 0.35) * vrel / wsum;
                    if (a != dragged) a.V -= n * (imp * wa);
                    if (b != dragged) b.V += n * (imp * wb);
                }
            }
        }

        // Bordes del panel
        // Todo el conjunto gira despacio alrededor del centro (el texto sigue derecho)
        double turn = 5 * Math.PI / 180 * dt; // 5 grados por segundo
        double cos = Math.Cos(turn), sin = Math.Sin(turn);
        foreach (var b in bubbles)
        {
            if (b == dragged || b.Entering) continue;
            var rel = b.P - c;
            b.P = c + new Vector(rel.X * cos - rel.Y * sin, rel.X * sin + rel.Y * cos);
        }

        foreach (var b in bubbles)
        {
            if (b == dragged) continue;
            double r = Math.Min(b.R, Math.Min(w, h) / 2);
            if (b.P.X < r) { b.P.X = r; if (b.V.X < 0) b.V.X = -b.V.X * 0.5; }
            if (b.P.X > w - r) { b.P.X = w - r; if (b.V.X > 0) b.V.X = -b.V.X * 0.5; }
            if (!b.Entering && b.P.Y < r) { b.P.Y = r; if (b.V.Y < 0) b.V.Y = -b.V.Y * 0.5; }
            if (b.P.Y > h - r) { b.P.Y = h - r; if (b.V.Y > 0) b.V.Y = -b.V.Y * 0.5; }
        }
    }

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);

    // ---------- Mouse ----------

    Bubble? HitTest(Point p)
    {
        for (int i = bubbles.Count - 1; i >= 0; i--)
            if ((bubbles[i].P - p).Length <= bubbles[i].R) return bubbles[i];
        return null;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var p = e.GetPosition(this);
        if (pieMode)
        {
            var hit = PieHit(p);
            if (hit == null) BubbleClicked?.Invoke(null);
            else if (e.ClickCount == 2) BubbleDoubleClicked?.Invoke(hit);
            else BubbleClicked?.Invoke(hit);
            e.Handled = true;
            return;
        }
        var b = HitTest(p);
        if (b == null) { BubbleClicked?.Invoke(null); return; }
        if (e.ClickCount == 2) { BubbleDoubleClicked?.Invoke(b.Tag); e.Handled = true; return; }

        dragged = b;
        // La burbuja agarrada se dibuja encima de las demás
        bubbles.Remove(b); bubbles.Add(b);
        dragOffset = b.P - p;
        dragStart = lastMouse = p;
        lastMouseTime = clock.Elapsed.TotalSeconds;
        dragMoved = false;
        b.V = new Vector();
        CaptureMouse();
        Wake();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (dragged != null)
        {
            if ((p - dragStart).Length > 4) dragMoved = true;
            double now = clock.Elapsed.TotalSeconds;
            double dt = Math.Max(now - lastMouseTime, 1 / 240.0);
            var v = (p - lastMouse) / dt;
            dragged.V = dragged.V * 0.5 + v * 0.5; // velocidad para lanzarla al soltar
            lastMouse = p; lastMouseTime = now;
            var np = p + dragOffset;
            double r = dragged.R;
            dragged.P = new Point(Math.Clamp(np.X, r, Math.Max(r, ActualWidth - r)),
                                  Math.Clamp(np.Y, r, Math.Max(r, ActualHeight - r)));
            Wake();
            return;
        }
        if (pieMode)
        {
            var ph = PieHit(p);
            Cursor = ph != null ? Cursors.Hand : null;
            if (ph != hoveredSlice) { hoveredSlice = ph; InvalidateVisual(); }
            return;
        }
        var hit = HitTest(p);
        Cursor = hit != null ? Cursors.Hand : null;
        if (hit != hovered) { hovered = hit; InvalidateVisual(); }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragged == null) return;
        var b = dragged;
        dragged = null;
        ReleaseMouseCapture();
        // Si se soltó hace rato sin mover el mouse, no se lanza
        if (clock.Elapsed.TotalSeconds - lastMouseTime > 0.08) b.V = new Vector();
        if (b.V.Length > 2500) b.V = b.V / b.V.Length * 2500;
        if (!dragMoved) { b.V = new Vector(); BubbleClicked?.Invoke(b.Tag); }
        Wake();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        dragged = null;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hovered != null || hoveredSlice != null) { hovered = null; hoveredSlice = null; InvalidateVisual(); }
    }

    // ---------- Dibujo ----------

    readonly Dictionary<string, Brush> fills = new();

    Brush FillFor(string hex)
    {
        if (fills.TryGetValue(hex, out var br)) return br;
        var col = ColorUtil.ToBrush(hex) is SolidColorBrush s ? s.Color : Colors.Gray;
        var light = Color.FromRgb((byte)(col.R + (255 - col.R) * 0.28), (byte)(col.G + (255 - col.G) * 0.28),
                                  (byte)(col.B + (255 - col.B) * 0.28));
        var g = new RadialGradientBrush(light, col) { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.4, 0.38), RadiusX = 0.75, RadiusY = 0.75 };
        g.Freeze();
        fills[hex] = g;
        return g;
    }

    internal static bool IsLight(string hex)
    {
        var col = ColorUtil.ToBrush(hex) is SolidColorBrush s ? s.Color : Colors.Gray;
        return 0.299 * col.R + 0.587 * col.G + 0.114 * col.B > 186;
    }

    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    static readonly Typeface FaceNormal = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        // Fondo transparente para recibir clics en todo el panel
        // Fondo con una cuadrícula de puntitos (también recibe los clics en todo el panel)
        dc.DrawRectangle(TryFindResource("SidebarBg") as Brush ?? Brushes.Transparent, null, new Rect(RenderSize));
        dc.DrawRectangle(DotGrid(), null, new Rect(RenderSize));
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var textBrush = TryFindResource("Text") as Brush ?? Brushes.White;
        var muted = TryFindResource("Muted") as Brush ?? Brushes.Gray;

        if (pieMode && bubbles.Count > 0) { RenderPie(dc, ppd, textBrush, muted); return; }

        if (bubbles.Count == 0)
        {
            var ft = new FormattedText(L.T("No tags yet.\nCreate one below and it will appear here.", "Aún no hay etiquetas.\nCrea una abajo y aparecerá aquí."), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, FaceNormal, 14, muted, ppd) { TextAlignment = TextAlignment.Center };
            dc.DrawText(ft, new Point(ActualWidth / 2, ActualHeight / 2 - ft.Height / 2));
            return;
        }

        var shadow = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
        foreach (var b in bubbles)
        {
            if (b.R < 1.5) continue;
            dc.DrawEllipse(shadow, null, b.P + new Vector(0, 3), b.R, b.R);
            dc.DrawEllipse(FillFor(b.Tag.Color), null, b.P, b.R, b.R);
            if (highlight != null && b.Tag.Id == highlight.Id)
                dc.DrawEllipse(null, new Pen(textBrush, 3), b.P, b.R + 4, b.R + 4);
            else if (b == hovered)
                dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 2), b.P, b.R - 1, b.R - 1);

            if (b.R < 8) continue;
            var fg = IsLight(b.Tag.Color) ? new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)) : Brushes.White;
            // Las chicas llevan solo el nombre, con letra más pequeña
            double size = NameSize(b);
            var name = new FormattedText(b.Tag.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, size, fg, ppd)
            {
                MaxTextWidth = NameWidth(b),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
            };
            var count = new FormattedText(b.Count == 1 ? L.T("1 item", "1 elemento") : L.T($"{b.Count} items", $"{b.Count} elementos"), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, FaceNormal, Math.Max(9, size * 0.68), fg, ppd)
            {
                MaxTextWidth = b.R * 1.6,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
            };
            bool showCount = b.R >= 30;
            double total = name.Height + (showCount ? count.Height : 0);
            double y = b.P.Y - total / 2;
            dc.DrawText(name, new Point(b.P.X - name.MaxTextWidth / 2, y));
            if (showCount)
            {
                dc.PushOpacity(0.85);
                dc.DrawText(count, new Point(b.P.X - count.MaxTextWidth / 2, y + name.Height));
                dc.Pop();
            }
        }

        // Nombre de la burbuja bajo el mouse si es muy chica para llevar texto
        if (hovered is { } hb && NameTrimmed(hb, ppd))
        {
            var ft = new FormattedText(hb.Tag.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, 12, textBrush, ppd);
            var at = new Point(hb.P.X - ft.Width / 2, hb.P.Y - hb.R - ft.Height - 6);
            var bg = TryFindResource("Card") as Brush ?? Brushes.Black;
            dc.DrawRoundedRectangle(bg, new Pen(TryFindResource("Line") as Brush ?? Brushes.Gray, 1),
                new Rect(at.X - 6, at.Y - 2, ft.Width + 12, ft.Height + 4), 4, 4);
            dc.DrawText(ft, at);
        }
    }

    static double NameSize(Bubble b) => b.R < 30 ? Math.Clamp(b.R * 0.36, 8, 11) : Math.Clamp(b.R * 0.26, 10, 20);
    static double NameWidth(Bubble b) => b.R * (b.R < 30 ? 1.75 : 1.6);

    /// <summary>¿El nombre no cabe entero dentro de la burbuja? (entonces se muestra completo al pasar el mouse)</summary>
    static bool NameTrimmed(Bubble b, double ppd)
    {
        var ft = new FormattedText(b.Tag.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, NameSize(b), Brushes.White, ppd);
        return ft.Width > NameWidth(b);
    }

    Brush? dotBrush;
    Color dotColor;

    /// <summary>Puntitos cada 36 px, del color «Muted» muy suave (se adapta al modo claro / oscuro).</summary>
    Brush DotGrid()
    {
        var baseCol = TryFindResource("Muted") is SolidColorBrush m ? m.Color : Colors.Gray;
        var col = Color.FromArgb(0x48, baseCol.R, baseCol.G, baseCol.B);
        if (dotBrush != null && col == dotColor) return dotBrush;
        var brush = MakeDotGrid(col);
        brush.Freeze();
        dotColor = col;
        return dotBrush = brush;
    }

    /// <summary>El color de los puntitos según el tema: «Muted» muy suave.</summary>
    public static Color DotColor(FrameworkElement where)
    {
        var baseCol = where.TryFindResource("Muted") is SolidColorBrush m ? m.Color : Colors.Gray;
        return Color.FromArgb(0x48, baseCol.R, baseCol.G, baseCol.B);
    }

    /// <summary>Puntitos cada 36 px (también los usa el lienzo de Ideas, para que se vean iguales).</summary>
    public static DrawingBrush MakeDotGrid(Color col)
    {
        const double cell = 36;
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, cell, cell))));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(col), null, new EllipseGeometry(new Point(cell / 2, cell / 2), 1.2, 1.2)));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, cell, cell),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, cell, cell),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        return brush;
    }

    // ---------- Diagrama de pastel (con hueco en medio y nombres con líneas) ----------

    sealed record Slice(FileTag Tag, int Count, double Start, double Sweep);
    sealed record LegendRow(FileTag Tag, Rect Bounds);

    readonly List<Slice> slices = new();
    readonly List<LegendRow> legendRows = new();
    Point pieCenter;
    double pieRadius;
    double pieInner;
    FileTag? hoveredSlice;

    FileTag? PieHit(Point p)
    {
        foreach (var row in legendRows)
            if (row.Bounds.Contains(p)) return row.Tag;
        var v = p - pieCenter;
        if (pieRadius <= 0 || v.Length > pieRadius + 10 || v.Length < pieInner) return null;
        double ang = Math.Atan2(v.Y, v.X) * 180 / Math.PI + 90; // 0 = arriba, sentido horario
        if (ang < 0) ang += 360;
        foreach (var s in slices)
            if (ang >= s.Start && ang < s.Start + s.Sweep) return s.Tag;
        return null;
    }

    static Point OnCircle(Point c, double r, double deg)
    {
        double rad = (deg - 90) * Math.PI / 180;
        return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
    }

    sealed class Label
    {
        public required Slice Slice;
        public required Point Edge;   // borde del anillo
        public required Point Elbow;  // codo de la línea
        public double Y;              // altura final del texto (ya sin encimarse)
        public bool Right;
    }

    void RenderPie(DrawingContext dc, double ppd, Brush textBrush, Brush muted)
    {
        slices.Clear();
        legendRows.Clear();
        double w = ActualWidth, h = ActualHeight;
        var sorted = bubbles.Where(b => b.Count > 0).Select(b => (b.Tag, b.Count))
            .OrderByDescending(i => i.Count).ThenBy(i => i.Tag.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        // Se alternan grandes y chicas para que las porciones finas (y sus nombres) queden repartidas
        // alrededor del anillo y las líneas no se amontonen de un solo lado
        var items = new List<(FileTag Tag, int Count)>();
        for (int lo = 0, hi = sorted.Count - 1; lo <= hi; lo++, hi--)
        {
            items.Add(sorted[lo]);
            if (hi != lo) items.Add(sorted[hi]);
        }
        int total = items.Sum(i => i.Count);

        // Anillo centrado, con espacio a los lados para los nombres
        double r = Math.Max(30, Math.Min(h / 2 - 30, (w - 2 * 170) / 2));
        double inner = r * 0.58;
        var c = new Point(w / 2, h / 2);
        pieCenter = c; pieRadius = r; pieInner = inner;
        var bg = TryFindResource("SidebarBg") as Brush ?? Brushes.Black;
        var sep = new Pen(bg, 2.5);
        string? focusId = (hoveredSlice ?? highlight)?.Id;

        if (total == 0)
        {
            dc.DrawEllipse(null, new Pen(muted, 2) { DashStyle = DashStyles.Dash }, c, r, r);
            dc.DrawEllipse(null, new Pen(muted, 2) { DashStyle = DashStyles.Dash }, c, inner, inner);
            var ft = new FormattedText(L.T("No tag\nhas items yet.", "Ninguna etiqueta\ntiene elementos todavía."), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, FaceNormal, 13, muted, ppd) { TextAlignment = TextAlignment.Center };
            dc.DrawText(ft, new Point(c.X, c.Y - ft.Height / 2));
            return;
        }

        // Porciones (se van abriendo en el sentido del reloj al aparecer)
        double ease = 1 - Math.Pow(1 - pieProgress, 3);
        double limit = 360 * ease;
        double start = 0;
        foreach (var (tag, count) in items)
        {
            double sweep = 360.0 * count / total;
            var slice = new Slice(tag, count, start, sweep);
            slices.Add(slice);
            double from = start, to = Math.Min(start + sweep, limit);
            start += sweep;
            if (to <= from) continue;

            bool isFocus = tag.Id == focusId;
            var off = isFocus ? OnCircle(new Point(0, 0), 8, (from + to) / 2) - new Point(0, 0) : new Vector();
            var sc = c + off;
            var fill = ColorUtil.ToBrush(tag.Color);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                if (to - from >= 359.99)
                {
                    // Una sola etiqueta: anillo completo
                    ctx.BeginFigure(new Point(sc.X, sc.Y - r), true, true);
                    ctx.ArcTo(new Point(sc.X, sc.Y + r), new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
                    ctx.ArcTo(new Point(sc.X, sc.Y - r), new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
                    ctx.BeginFigure(new Point(sc.X, sc.Y - inner), true, true);
                    ctx.ArcTo(new Point(sc.X, sc.Y + inner), new Size(inner, inner), 0, true, SweepDirection.Counterclockwise, true, false);
                    ctx.ArcTo(new Point(sc.X, sc.Y - inner), new Size(inner, inner), 0, true, SweepDirection.Counterclockwise, true, false);
                }
                else
                {
                    bool large = to - from > 180;
                    ctx.BeginFigure(OnCircle(sc, inner, from), true, true);
                    ctx.LineTo(OnCircle(sc, r, from), true, true);
                    ctx.ArcTo(OnCircle(sc, r, to), new Size(r, r), 0, large, SweepDirection.Clockwise, true, true);
                    ctx.LineTo(OnCircle(sc, inner, to), true, true);
                    ctx.ArcTo(OnCircle(sc, inner, from), new Size(inner, inner), 0, large, SweepDirection.Counterclockwise, true, true);
                }
            }
            g.Freeze();
            dc.DrawGeometry(fill, sep, g);
        }

        // Centro del anillo: total, o la etiqueta bajo el mouse / elegida
        var focusSlice = slices.FirstOrDefault(s => s.Tag.Id == focusId);
        string big = focusSlice != null ? $"{Math.Round(100.0 * focusSlice.Count / total)}%" : total.ToString();
        string small = focusSlice != null ? focusSlice.Tag.Label : (total == 1 ? L.T("item", "elemento") : L.T("items", "elementos"));
        var bigText = new FormattedText(big, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face,
            Math.Clamp(inner * 0.42, 14, 34), textBrush, ppd);
        var smallText = new FormattedText(small, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, FaceNormal,
            Math.Clamp(inner * 0.16, 10, 14), muted, ppd)
        {
            MaxTextWidth = inner * 1.6, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
        };
        double th = bigText.Height + smallText.Height;
        dc.DrawText(bigText, new Point(c.X - bigText.Width / 2, c.Y - th / 2));
        dc.DrawText(smallText, new Point(c.X - smallText.MaxTextWidth / 2, c.Y - th / 2 + bigText.Height));

        if (pieProgress < 1) return; // los nombres salen cuando termina de abrirse

        // Nombres con líneas: cada porción saca una línea hacia afuera y luego hacia el lado
        var labels = slices.Select(s =>
        {
            double mid = s.Start + s.Sweep / 2;
            var elbow = OnCircle(c, r + 18, mid);
            return new Label { Slice = s, Edge = OnCircle(c, r + 2, mid), Elbow = elbow, Y = elbow.Y, Right = elbow.X >= c.X };
        }).ToList();

        const double rowH = 19;
        foreach (var side in new[] { true, false })
        {
            var group = labels.Where(l => l.Right == side).OrderBy(l => l.Y).ToList();
            // Separar los que quedan encimados (hacia abajo y luego hacia arriba si se salen)
            for (int k = 0; k < group.Count; k++)
            {
                double minY = k == 0 ? 10 : group[k - 1].Y + rowH;
                if (group[k].Y < minY) group[k].Y = minY;
            }
            for (int k = group.Count - 1; k >= 0; k--)
            {
                double maxY = k == group.Count - 1 ? h - 10 : group[k + 1].Y - rowH;
                if (group[k].Y > maxY) group[k].Y = maxY;
            }
        }

        foreach (var l in labels)
        {
            var s = l.Slice;
            bool isFocus = s.Tag.Id == focusId;
            var color = ColorUtil.ToBrush(s.Tag.Color);
            var pen = new Pen(color, isFocus ? 2 : 1.2);
            double endX = l.Right ? c.X + r + 34 : c.X - r - 34;
            var elbow = new Point(l.Elbow.X, l.Y);
            var end = new Point(endX, l.Y);
            // Si el codo quedó más afuera que el final, la línea va directa
            if (l.Right ? elbow.X > endX : elbow.X < endX) elbow = new Point(endX, l.Y);
            dc.DrawLine(pen, l.Edge, elbow);
            dc.DrawLine(pen, elbow, end);
            dc.DrawEllipse(color, null, l.Edge, 2.2, 2.2);

            var name = new FormattedText(s.Tag.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                isFocus ? Face : FaceNormal, 12.5, textBrush, ppd)
            { MaxTextWidth = Math.Max(30, (l.Right ? w - endX : endX) - 70), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            var info = new FormattedText($"{s.Count} · {Math.Round(100.0 * s.Count / total)}%", CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, FaceNormal, 11, muted, ppd);
            double textW = Math.Min(name.Width, name.MaxTextWidth) + 6 + info.Width;
            double x = l.Right ? endX + 6 : endX - 6 - textW;
            double y = l.Y - name.Height / 2;
            dc.DrawText(name, new Point(x, y));
            dc.DrawText(info, new Point(x + Math.Min(name.Width, name.MaxTextWidth) + 6, l.Y - info.Height / 2));
            legendRows.Add(new LegendRow(s.Tag, new Rect(x - 4, y - 2, textW + 8, name.Height + 4)));
        }
    }
}