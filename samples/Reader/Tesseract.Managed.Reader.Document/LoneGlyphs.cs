// The big lone characters that the layout analysis of the engine drops: the number of a chapter over its title, a big
// initial standing apart. Tesseract makes no text line of a single blob far from all others, so the "9" over a chapter title
// is lost even by Tesseract itself. Recognized on their own (the region of the character as one block), they are read well.
// They are found in the page image as big marks that no block of the page covers and that stand alone, and are kept when
// the engine reads them with confidence as a few letters or digits.
using System;
using System.Collections.Generic;
using System.Linq;
using Leptonica;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

public static class LoneGlyphs
{
    // The most lone characters looked at on a page: a page of scattered marks is a picture, not a chapter opening.
    private const int MaxCandidates = 3;

    // The confidence from which a lone character is kept.
    private const float MinConfidence = 80;

    /// <summary>
    /// Adds the big lone characters of the page that the engine missed, recognized with the model on their own. The page
    /// image is the one the page was recognized from. Returns the page as it is when there are none.
    /// </summary>
    public static OcrPage Add(OcrPage page, Pix image, OcrModel model)
    {
        var lines = page.Blocks.SelectMany(b => b.Paragraphs).SelectMany(p => p.Lines).Select(l => l.Bounds).ToList();
        if (lines.Count == 0 || image.Width != page.Width || image.Height != page.Height)
        {
            return page;
        }
        int lineHeight = lines.Select(l => l.Height).OrderBy(h => h).ElementAt(lines.Count / 2);
        List<OcrRect> candidates = Candidates(page, image, lineHeight);
        if (candidates.Count == 0 || candidates.Count > MaxCandidates)
        {
            return page;
        }
        var blocks = page.Blocks.ToList();
        string text = page.Text;
        foreach (OcrRect candidate in candidates)
        {
            int margin = candidate.Height / 2;
            var region = new OcrRect(Math.Max(0, candidate.Left - margin), Math.Max(0, candidate.Top - margin),
                                     Math.Min(image.Width, candidate.Right + margin) - Math.Max(0, candidate.Left - margin),
                                     Math.Min(image.Height, candidate.Bottom + margin) - Math.Max(0, candidate.Top - margin));
            using var engine = new OcrEngine(model, new OcrOptions { PageSegMode = PageSegMode.PSM_SINGLE_BLOCK, Region = region });
            OcrPage found = engine.Recognize(image);
            string read = found.Text.Trim();
            if (found.MeanConfidence < MinConfidence || read.Length == 0 || read.Length > 4 || !read.All(char.IsLetterOrDigit))
            {
                continue;
            }
            foreach (OcrBlock block in found.Blocks.Where(b => b.Paragraphs.Count > 0))
            {
                // In the reading order by the top: before the first block that starts below it. The text of the page gets it
                // at the start or the end only; the builder reads the blocks.
                int at = blocks.FindIndex(b => b.Bounds.Top > block.Bounds.Top);
                blocks.Insert(at < 0 ? blocks.Count : at, block);
                // A paragraph of its own, as the engine separates them.
                text = at == 0 ? read + "\n\n" + text : text + "\n" + read + "\n";
            }
        }
        return blocks.Count == page.Blocks.Count ? page : page with { Blocks = blocks, Text = text };
    }

    // The marks of the page that may be lone characters: one to eight lines of text high, not much wider than high (or a
    // few such marks side by side, "12"), outside every block, with no other ink around them.
    private static List<OcrRect> Candidates(OcrPage page, Pix image, int lineHeight)
    {
        Pix binary = image.Depth == 1 ? image : image.ConvertTo8(false).ConvertTo1(128);
        Boxa boxes = binary.ConnCompBB(8);
        var marks = new List<OcrRect>();
        for (int i = 0; i < boxes.Count; i++)
        {
            Box b = boxes.GetBox(i, L.L_CLONE);
            marks.Add(new OcrRect(b.X, b.Y, b.Width, b.Height));
        }
        // The letters of the headings are as big; what a block covers is read already.
        var big = marks.Where(m => m.Height >= lineHeight && m.Height <= 8 * lineHeight && m.Width <= 1.5 * m.Height &&
                                   !page.Blocks.Any(b => Overlap(b.Bounds, m)))
                       .ToList();
        if (big.Count > 10 * MaxCandidates)
        {
            return new List<OcrRect>();
        }
        // The big marks next to each other on one level make one group.
        var groups = new List<OcrRect>();
        foreach (OcrRect m in big.OrderBy(m => m.Left))
        {
            int at = groups.FindIndex(g => m.Left - g.Right < m.Height / 2 && m.Left >= g.Left &&
                                           Math.Min(g.Bottom, m.Bottom) - Math.Max(g.Top, m.Top) > m.Height / 2);
            if (at >= 0)
            {
                groups[at] = Union(groups[at], m);
            }
            else
            {
                groups.Add(m);
            }
        }
        var result = new List<OcrRect>();
        foreach (OcrRect g in groups)
        {
            OcrRect around = Inflate(g, g.Height);
            bool covered = page.Blocks.Any(b => Overlap(b.Bounds, Inflate(g, g.Height / 4)));
            // Specks of dust do not count; anything bigger near the group means it is part of something else.
            bool alone = !marks.Any(m => Overlap(m, around) && !Inside(m, g) && Math.Max(m.Width, m.Height) > g.Height / 5);
            if (!covered && alone)
            {
                result.Add(g);
            }
        }
        return result;
    }

    private static bool Overlap(OcrRect a, OcrRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static bool Inside(OcrRect a, OcrRect b) =>
        a.Left >= b.Left && a.Right <= b.Right && a.Top >= b.Top && a.Bottom <= b.Bottom;

    private static OcrRect Inflate(OcrRect r, int by) => new(r.Left - by, r.Top - by, r.Width + 2 * by, r.Height + 2 * by);

    private static OcrRect Union(OcrRect a, OcrRect b)
    {
        int left = Math.Min(a.Left, b.Left);
        int top = Math.Min(a.Top, b.Top);
        return new OcrRect(left, top, Math.Max(a.Right, b.Right) - left, Math.Max(a.Bottom, b.Bottom) - top);
    }
}
