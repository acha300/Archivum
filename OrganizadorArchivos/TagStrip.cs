using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OrganizadorArchivos;

/// <summary>
/// Etiquetas de una fila de la lista. Si caben en una línea se muestran con su nombre;
/// si no caben (columna llena), solo círculos de colores. El nombre sale al pasar el mouse.
/// </summary>
public class TagStrip : FrameworkElement
{
    public static readonly DependencyProperty TagsProperty = DependencyProperty.Register(
        nameof(Tags), typeof(IList<FileTag>), typeof(TagStrip),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((TagStrip)d).UpdateToolTip()));

    public IList<FileTag>? Tags
    {
        get => (IList<FileTag>?)GetValue(TagsProperty);
        set => SetValue(TagsProperty, value);
    }

    // Las bolitas miden lo mismo de alto que las etiquetas con nombre
    const double FontSz = 12, PadX = 8, ChipH = 20, Gap = 4, Dot = ChipH, DotGap = 4, RowGap = 2;

    bool dots;
    List<FormattedText> texts = new();

    void UpdateToolTip()
    {
        var t = Tags;
        ToolTip = t is { Count: > 0 } ? string.Join(", ", t.Select(x => x.Label)) : null;
    }

    List<FormattedText> MakeTexts()
    {
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return (Tags ?? Array.Empty<FileTag>()).Select(t => new FormattedText(t.Label, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, face, FontSz, Brushes.White, dip)).ToList();
    }

    protected override Size MeasureOverride(Size available)
    {
        texts = MakeTexts();
        if (texts.Count == 0) { dots = false; return new Size(0, 0); }
        double chipsWidth = texts.Sum(t => t.WidthIncludingTrailingWhitespace + PadX * 2) + Gap * (texts.Count - 1);
        double width = double.IsInfinity(available.Width) ? chipsWidth : available.Width;
        dots = chipsWidth > width;
        if (!dots) return new Size(chipsWidth, ChipH + 2);

        // Círculos: los que quepan por línea (normalmente todos en una)
        int perRow = Math.Max(1, (int)((width + DotGap) / (Dot + DotGap)));
        int rows = (texts.Count + perRow - 1) / perRow;
        double w = Math.Min(texts.Count, perRow) * (Dot + DotGap) - DotGap;
        return new Size(w, Math.Max(ChipH + 2, rows * Dot + (rows - 1) * RowGap + 4));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var tags = Tags;
        if (tags == null || tags.Count == 0 || texts.Count != tags.Count) return;
        // Fondo transparente para que el globo con los nombres salga en toda la celda
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        if (!dots)
        {
            double x = 0, y = (RenderSize.Height - ChipH) / 2;
            for (int i = 0; i < tags.Count; i++)
            {
                double w = texts[i].WidthIncludingTrailingWhitespace + PadX * 2;
                dc.DrawRoundedRectangle(tags[i].Brush, null, new Rect(x, y, w, ChipH), 10, 10);
                dc.DrawText(texts[i], new Point(x + PadX, y + (ChipH - texts[i].Height) / 2));
                x += w + Gap;
            }
            return;
        }

        int perRow = Math.Max(1, (int)((RenderSize.Width + DotGap) / (Dot + DotGap)));
        int rows = (tags.Count + perRow - 1) / perRow;
        double top = (RenderSize.Height - (rows * Dot + (rows - 1) * RowGap)) / 2;
        for (int i = 0; i < tags.Count; i++)
        {
            int r = i / perRow, c = i % perRow;
            var center = new Point(c * (Dot + DotGap) + Dot / 2, top + r * (Dot + RowGap) + Dot / 2);
            dc.DrawEllipse(tags[i].Brush, null, center, Dot / 2, Dot / 2);
        }
    }
}
