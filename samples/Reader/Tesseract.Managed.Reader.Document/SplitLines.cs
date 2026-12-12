// The lines that the layout analysis of the engine cut in two. A line of small print (the key under a picture, a list of
// names) or of a dialogue is sometimes cut into pieces that go to two blocks, and the second piece is read much later.
// Two pieces of one line stand on the same row, near each other, and the second one does not start a column (other
// lines do not start where it starts). They are joined back.
using System;
using System.Collections.Generic;
using System.Linq;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

internal static class SplitLines
{
    // The widest gap between two pieces of one line, in heights of the body lines of the page (small print has lower lines,
    // so its own height would be too strict). Two columns can be as near: they are told apart by their left edges.
    private const double MaxGap = 2.0;

    internal static OcrPage Join(OcrPage page)
    {
        var lines = page.Blocks.Where(b => IsText(b.Type)).SelectMany(b => b.Paragraphs).SelectMany(p => p.Lines).ToList();
        if (lines.Count == 0)
        {
            return page;
        }
        var heights = lines.Select(l => l.Bounds.Height).OrderBy(h => h).ToList();
        int body = heights[heights.Count / 2];
        var joined = new Dictionary<OcrLine, OcrLine?>(ReferenceEqualityComparer.Instance);
        foreach (OcrLine left in lines.OrderBy(l => l.Bounds.Left))
        {
            if (joined.ContainsKey(left))
            {
                continue;
            }
            OcrLine current = left;
            while (true)
            {
                OcrLine c = current;
                OcrLine? next = lines.Where(l => !ReferenceEquals(l, left) && !joined.ContainsKey(l) && SameRow(c, l, body) &&
                                                 !StartsColumn(l, lines, body))
                                     .OrderBy(l => l.Bounds.Left).FirstOrDefault();
                if (next == null)
                {
                    break;
                }
                current = Merge(current, next);
                joined[next] = null;
            }
            if (!ReferenceEquals(current, left))
            {
                joined[left] = current;
            }
        }
        if (joined.Count == 0)
        {
            return page;
        }
        var blocks = new List<OcrBlock>();
        foreach (OcrBlock block in page.Blocks)
        {
            if (!IsText(block.Type) || !block.Paragraphs.SelectMany(p => p.Lines).Any(joined.ContainsKey))
            {
                blocks.Add(block);
                continue;
            }
            var paragraphs = block.Paragraphs
                .Select(p => p with { Lines = p.Lines.Select(l => joined.TryGetValue(l, out OcrLine? j) ? j : l).OfType<OcrLine>().ToList() })
                .Where(p => p.Lines.Count > 0)
                .Select(p => p with { Bounds = Union(p.Lines.Select(l => l.Bounds)) })
                .ToList();
            if (paragraphs.Count > 0)
            {
                blocks.Add(block with { Bounds = Union(paragraphs.Select(p => p.Bounds)), Paragraphs = paragraphs });
            }
        }
        return page with { Blocks = blocks };
    }

    // The second line goes on the first one: the same row, to the right of it, nearly touching.
    private static bool SameRow(OcrLine a, OcrLine b, int body)
    {
        int h = Math.Min(a.Bounds.Height, b.Bounds.Height);
        int gap = b.Bounds.Left - a.Bounds.Right;
        double middleA = a.Bounds.Top + a.Bounds.Height / 2.0;
        double middleB = b.Bounds.Top + b.Bounds.Height / 2.0;
        return gap >= -h / 2 && gap <= MaxGap * body && Math.Abs(middleA - middleB) <= 0.4 * h &&
               Math.Abs(a.Bounds.Height - b.Bounds.Height) <= 0.5 * Math.Max(a.Bounds.Height, b.Bounds.Height);
    }

    // Two or more other lines (on other rows) start where the line starts: it is a line of a column.
    private static bool StartsColumn(OcrLine line, List<OcrLine> lines, int body) =>
        lines.Count(l => !ReferenceEquals(l, line) && Math.Abs(l.Bounds.Left - line.Bounds.Left) <= body / 2 &&
                         Math.Abs(l.Bounds.Top - line.Bounds.Top) > body / 2) >= 2;

    private static OcrLine Merge(OcrLine a, OcrLine b) => a with
    {
        Text = a.Text.TrimEnd() + " " + b.Text.TrimStart(),
        Bounds = Union(new[] { a.Bounds, b.Bounds }),
        Words = a.Words.Concat(b.Words).ToList(),
    };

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
        type == PolyBlockType.PT_CAPTION_TEXT || type == PolyBlockType.PT_UNKNOWN;
}
