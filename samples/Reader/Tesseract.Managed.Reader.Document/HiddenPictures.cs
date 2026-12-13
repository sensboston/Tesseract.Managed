// The pictures that the engine did not find. Line drawings (thin strokes on white) are often taken for noise by the layout
// analysis of the engine, and the page then has no image block where the drawing is. The text shows where it was: several
// lines in a row are narrow and stand at one side of the column, and the other side is empty of text. If that empty strip
// has ink in the page image, the ink is a picture. A drawing across the whole column (a chemical formula) leaves a tall gap
// between two lines of text instead; ink in such a gap is a picture too.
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

    // The height of a gap between lines of text, in lines, from which it may hold a drawing.
    private const int MinGapLines = 4;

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
        // The gaps across the column: from the lowest bottom so far to the top of the next line (also on pages of two columns).
        // The rules that the engine found (over a figure, under the running head) are not ink of a picture.
        var rules = page.Blocks.Where(b => b.Type is PolyBlockType.PT_HORZ_LINE or PolyBlockType.PT_VERT_LINE).Select(b => b.Bounds).ToList();
        int lowest = lines[0].Bottom;
        for (int i = 1; i < lines.Count; i++)
        {
            if (lines[i].Top - lowest >= MinGapLines * lineHeight)
            {
                var gap = new OcrRect(columnLeft, lowest + 2, column, lines[i].Top - lowest - 4);
                bool taken = found.Any(f => Overlap(f, gap)) || page.Blocks.Any(b => !IsText(b.Type) && !rules.Contains(b.Bounds) && Overlap(b.Bounds, gap));
                if (!taken && Ink(getImage(), page, gap, lineHeight, rules) is OcrRect ink)
                {
                    found.Add(ink);
                }
            }
            lowest = Math.Max(lowest, lines[i].Bottom);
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
    // rules: boxes (in the coordinates of the page) whose ink does not count.
    private static OcrRect? Ink(Pix? image, OcrPage page, OcrRect strip, int lineHeight, IReadOnlyList<OcrRect>? rules = null)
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
        foreach (OcrRect r in rules ?? Array.Empty<OcrRect>())
        {
            // A little more than the box of the rule (its edges are not always in it), within the strip.
            int x0 = Math.Max(0, (int)((r.Left - strip.Left) * sx) - 3);
            int y0 = Math.Max(0, (int)((r.Top - strip.Top) * sy) - 3);
            int x1 = Math.Min(binary.Width, (int)((r.Right - strip.Left) * sx) + 3);
            int y1 = Math.Min(binary.Height, (int)((r.Bottom - strip.Top) * sy) + 3);
            if (x1 > x0 && y1 > y0)
            {
                binary.ClearInRect(Box.Create(x0, y0, x1 - x0, y1 - y0));
            }
        }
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
