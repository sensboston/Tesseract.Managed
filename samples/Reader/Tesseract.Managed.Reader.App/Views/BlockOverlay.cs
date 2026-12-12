using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Views;

/// <summary>
/// Draws the blocks that the layout analysis found over the page image: text blue, pictures green, tables orange. It has
/// the size of the image control; the page is shown with Stretch=Uniform, so the same fit is computed here.
/// </summary>
public sealed class BlockOverlay : Control
{
    private static readonly Color TextColor = Color.FromRgb(0x30, 0x70, 0xE0);
    private static readonly Color PictureColor = Color.FromRgb(0x20, 0xA0, 0x40);
    private static readonly Color TableColor = Color.FromRgb(0xF0, 0x80, 0x20);

    private IReadOnlyList<OcrBlock>? blocks_;
    private int imageWidth_;
    private int imageHeight_;

    /// <summary>Sets what to draw; null or an empty list draws nothing. The size is the size of the page image in pixels.</summary>
    public void SetBlocks(IReadOnlyList<OcrBlock>? blocks, int imageWidth, int imageHeight)
    {
        blocks_ = blocks;
        imageWidth_ = imageWidth;
        imageHeight_ = imageHeight;
        InvalidateVisual();
    }

    /// <summary>The kind of block as the viewer shows it.</summary>
    public enum Kind
    {
        None,
        Text,
        Picture,
        Table,
    }

    /// <summary>Text, picture or table; separator lines and noise are not drawn.</summary>
    public static Kind KindOf(PolyBlockType type)
    {
        switch (type)
        {
            case PolyBlockType.PT_FLOWING_TEXT:
            case PolyBlockType.PT_HEADING_TEXT:
            case PolyBlockType.PT_PULLOUT_TEXT:
            case PolyBlockType.PT_VERTICAL_TEXT:
            case PolyBlockType.PT_CAPTION_TEXT:
            case PolyBlockType.PT_EQUATION:
            case PolyBlockType.PT_INLINE_EQUATION:
                return Kind.Text;
            case PolyBlockType.PT_FLOWING_IMAGE:
            case PolyBlockType.PT_HEADING_IMAGE:
            case PolyBlockType.PT_PULLOUT_IMAGE:
                return Kind.Picture;
            case PolyBlockType.PT_TABLE:
                return Kind.Table;
            default:
                return Kind.None;
        }
    }

    /// <summary>
    /// The outline of a paragraph that follows its lines: a step where the edges of the lines change (by more than half a
    /// line), drawn in the middle of the space between the lines. Around a picture the text is not a rectangle.
    /// </summary>
    public static IReadOnlyList<OcrPoint> Outline(IReadOnlyList<OcrRect> lines)
    {
        var rows = new List<(int Left, int Top, int Right, int Bottom)>();
        foreach (OcrRect l in lines.OrderBy(l => l.Top))
        {
            if (rows.Count > 0)
            {
                var last = rows[^1];
                int half = l.Height / 2;
                if (System.Math.Abs(l.Left - last.Left) <= half && System.Math.Abs(l.Right - last.Right) <= half)
                {
                    rows[^1] = (System.Math.Min(last.Left, l.Left), last.Top, System.Math.Max(last.Right, l.Right), System.Math.Max(last.Bottom, l.Bottom));
                    continue;
                }
            }
            rows.Add((l.Left, l.Top, l.Right, l.Bottom));
        }
        // The border between two rows in the middle of the space between them.
        var tops = new int[rows.Count];
        var bottoms = new int[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            tops[i] = i == 0 ? rows[i].Top : (rows[i - 1].Bottom + rows[i].Top) / 2;
            bottoms[i] = i == rows.Count - 1 ? rows[i].Bottom : (rows[i].Bottom + rows[i + 1].Top) / 2;
        }
        var points = new List<OcrPoint>();
        for (int i = 0; i < rows.Count; i++)
        {
            points.Add(new OcrPoint(rows[i].Right, tops[i]));
            points.Add(new OcrPoint(rows[i].Right, bottoms[i]));
        }
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            points.Add(new OcrPoint(rows[i].Left, bottoms[i]));
            points.Add(new OcrPoint(rows[i].Left, tops[i]));
        }
        return points;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (blocks_ == null || imageWidth_ <= 0 || imageHeight_ <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }
        double scale = System.Math.Min(Bounds.Width / imageWidth_, Bounds.Height / imageHeight_);
        double dx = (Bounds.Width - imageWidth_ * scale) / 2;
        double dy = (Bounds.Height - imageHeight_ * scale) / 2;
        foreach (OcrBlock block in blocks_)
        {
            Kind kind = KindOf(block.Type);
            if (kind == Kind.None)
            {
                continue;
            }
            Color color = kind switch { Kind.Picture => PictureColor, Kind.Table => TableColor, _ => TextColor };
            var fill = new SolidColorBrush(color, 0.16);
            var pen = new Pen(new SolidColorBrush(color), 1.5);
            if (block.Polygon is { Count: >= 3 } polygon)
            {
                var geometry = new StreamGeometry();
                using (StreamGeometryContext g = geometry.Open())
                {
                    g.BeginFigure(new Point(dx + polygon[0].X * scale, dy + polygon[0].Y * scale), true);
                    for (int i = 1; i < polygon.Count; i++)
                    {
                        g.LineTo(new Point(dx + polygon[i].X * scale, dy + polygon[i].Y * scale));
                    }
                    g.EndFigure(true);
                }
                context.DrawGeometry(fill, pen, geometry);
                continue;
            }
            var rect = new Rect(dx + block.Bounds.Left * scale, dy + block.Bounds.Top * scale,
                                block.Bounds.Width * scale, block.Bounds.Height * scale);
            context.DrawRectangle(fill, pen, rect);
        }
    }
}
