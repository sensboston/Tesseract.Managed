// The pictures that the engine did not find. Line drawings (thin strokes on white) are often taken for noise by the layout
// analysis of the engine, and the page then has no image block where the drawing is. The text shows where it was: several
// lines in a row are narrow and stand at one side of the column, and the other side is empty of text. If that empty strip
// has ink in the page image, the ink is a picture.
using System;
using System.Collections.Generic;
using System.Linq;
using Leptonica;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

internal static class HiddenPictures
{
    // The fewest narrow lines in a row that leave room for a picture.
    private const int MinLines = 3;

    // The share of dark pixels in the box of the ink below which the strip is taken for empty (specks of dirt).
    private const double MinInk = 0.01;

    internal static OcrPage Find(OcrPage page, Func<Pix?> getImage)
    {
        // The lines by their words (without the specks of dirt that the engine makes words of).
        var lines = page.Blocks.Where(b => IsText(b.Type)).SelectMany(b => b.Paragraphs).SelectMany(p => p.Lines)
                        .Select(l => l.Words.Where(w => w.Text.Any(char.IsLetterOrDigit)).Select(w => w.Bounds).ToList())
                        .Where(w => w.Count > 0).Select(Union).OrderBy(r => r.Top).ToList();
        if (lines.Count < MinLines + 2)
        {
            return page;
        }
        // The text column: the edges of the long lines.
        int longest = lines.Max(l => l.Width);
        var full = lines.Where(l => l.Width >= 0.8 * longest).ToList();
        int columnLeft = Median(full.Select(l => l.Left));
        int columnRight = Median(full.Select(l => l.Right));
        int column = columnRight - columnLeft;
        int lineHeight = Median(lines.Select(l => l.Height));

        // Each line: narrow at the right of the column (+1), narrow at the left (-1), or neither (0).
        int SideOf(OcrRect l) =>
            l.Left > columnLeft + 0.25 * column && l.Right >= columnRight - 2 * lineHeight ? 1
            : l.Right < columnRight - 0.25 * column && l.Left <= columnLeft + 2 * lineHeight ? -1
            : 0;

        var found = new List<OcrRect>();
        for (int start = 0; start < lines.Count;)
        {
            int side = SideOf(lines[start]);
            int end = start;
            while (end + 1 < lines.Count && SideOf(lines[end + 1]) == side)
            {
                end++;
            }
            if (side != 0 && end - start + 1 >= MinLines)
            {
                var run = lines.GetRange(start, end - start + 1);
                int top = run[0].Top;
                int bottom = run[^1].Bottom;
                int left = side > 0 ? columnLeft : run.Max(l => l.Right) + lineHeight / 2;
                int right = side > 0 ? run.Min(l => l.Left) - lineHeight / 2 : columnRight;
                // Lines that reach into the strip from above or below (a caption under the drawing, the line over it) cut it.
                foreach (OcrRect l in lines.Where(l => l.Left < right && l.Right > left && l.Top < bottom && l.Bottom > top))
                {
                    if (l.Top + l.Height / 2 > (top + bottom) / 2)
                    {
                        bottom = Math.Min(bottom, l.Top - 2);
                    }
                    else
                    {
                        top = Math.Max(top, l.Bottom + 2);
                    }
                }
                var strip = new OcrRect(left, top, right - left, bottom - top);
                bool hasImage = page.Blocks.Any(b => !IsText(b.Type) && Overlap(b.Bounds, strip));
                if (strip.Width > 3 * lineHeight && strip.Height > 3 * lineHeight && !hasImage &&
                    Ink(getImage(), page, strip, lineHeight) is OcrRect ink)
                {
                    found.Add(ink);
                }
            }
            start = end + 1;
        }
        if (found.Count == 0)
        {
            return page;
        }
        var blocks = page.Blocks.ToList();
        foreach (OcrRect r in found)
        {
            Halftones.InsertInReadingOrder(blocks, new OcrBlock(PolyBlockType.PT_FLOWING_IMAGE, r, null, default, default, default, 0, Array.Empty<OcrParagraph>()));
        }
        return page with { Blocks = blocks };
    }

    // The box of the ink in the strip, in the coordinates of the page; null if there is too little ink for a picture.
    private static OcrRect? Ink(Pix? image, OcrPage page, OcrRect strip, int lineHeight)
    {
        if (image == null || page.Width <= 0 || page.Height <= 0)
        {
            return null;
        }
        double sx = (double)image.Width / page.Width;
        double sy = (double)image.Height / page.Height;
        Pix? clip = image.ClipRectangle(Box.Create((int)(strip.Left * sx), (int)(strip.Top * sy),
                                                   Math.Max(1, (int)(strip.Width * sx)), Math.Max(1, (int)(strip.Height * sy))), out _);
        if (clip == null)
        {
            return null;
        }
        Pix binary = clip.Depth == 1 ? clip : clip.ConvertTo1(128);
        binary.ClipToForeground(out Pix? ink, out Box? box);
        if (ink == null || box == null)
        {
            return null;
        }
        double dark = ink.CountPixels(null) / (double)Math.Max(1, ink.Width * ink.Height);
        var bounds = new OcrRect(strip.Left + (int)(box.X / sx), strip.Top + (int)(box.Y / sy), (int)(box.Width / sx), (int)(box.Height / sy));
        return dark >= MinInk && bounds.Width >= 3 * lineHeight && bounds.Height >= 3 * lineHeight ? bounds : null;
    }

    private static bool Overlap(OcrRect a, OcrRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static int Median(IEnumerable<int> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }

    private static OcrRect Union(IEnumerable<OcrRect> rects)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (OcrRect r in rects)
        {
            left = Math.Min(left, r.Left);
            top = Math.Min(top, r.Top);
            right = Math.Max(right, r.Right);
            bottom = Math.Max(bottom, r.Bottom);
        }
        return new OcrRect(left, top, right - left, bottom - top);
    }

    private static bool IsText(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_TEXT || type == PolyBlockType.PT_HEADING_TEXT || type == PolyBlockType.PT_PULLOUT_TEXT ||
        type == PolyBlockType.PT_CAPTION_TEXT || type == PolyBlockType.PT_TABLE || type == PolyBlockType.PT_UNKNOWN;
}
