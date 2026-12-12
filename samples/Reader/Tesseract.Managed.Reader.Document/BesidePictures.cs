// The lines of the engine that run across the edge of a picture. When a picture stands at one side of the text, its caption
// (under it) and the text beside the caption are on the same rows, and the layout analysis of the engine often joins them
// into one line: "канатами. Вам зна- Рис. 3. Земля в каждый момент". Two such columns side by side may even be taken for a
// table. This step cuts those lines at the edge of the picture before the page is analyzed: the words on the side of the
// picture become a caption block right after the picture, the others stay where they were.
using System;
using System.Collections.Generic;
using System.Linq;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

internal static class BesidePictures
{
    // How far below a picture its caption may go, in line heights.
    private const double CaptionLines = 7;

    // The smallest gap between the two parts of a cut line, in line heights (the words of a line are nearer).
    private const double MinGap = 0.6;

    // The labels of a drawing that the engine joined to a line of the text beside it ("притяжением этих К"): in a line that
    // runs into a picture, the words in the picture after a wide gap belong to the picture and leave the text, unless they
    // read as words. The words that go on with the usual spaces are text that runs into the box of the picture.
    internal static OcrPage DropLabels(OcrPage page)
    {
        var pictures = page.Blocks.Where(b => IsImage(b.Type)).Select(b => b.Bounds).ToList();
        if (pictures.Count == 0)
        {
            return page;
        }
        bool changed = false;
        var blocks = page.Blocks.Select(block =>
        {
            if (!IsText(block.Type))
            {
                return block;
            }
            var paragraphs = block.Paragraphs.Select(paragraph =>
            {
                var lines = paragraph.Lines.Select(line =>
                {
                    foreach (OcrRect p in pictures)
                    {
                        OcrLine? kept = WithoutLabels(line, p);
                        if (!ReferenceEquals(kept, line))
                        {
                            changed = true;
                            return kept;
                        }
                    }
                    return line;
                }).OfType<OcrLine>().ToList();
                return lines.Count == paragraph.Lines.Count && lines.SequenceEqual(paragraph.Lines)
                    ? paragraph
                    : paragraph with { Lines = lines, Bounds = lines.Count > 0 ? Union(lines.Select(l => l.Bounds)) : paragraph.Bounds };
            }).Where(x => x.Lines.Count > 0).ToList();
            return paragraphs.Count == 0 ? block with { Paragraphs = paragraphs }
                                         : block with { Paragraphs = paragraphs, Bounds = Union(paragraphs.Select(x => x.Bounds)) };
        }).Where(b => !IsText(b.Type) || b.Paragraphs.Count > 0).ToList();
        return changed ? page with { Blocks = blocks } : page;
    }

    // The line without the words that are in the picture after a wide gap; the same line if there are none, null if no word
    // is left.
    private static OcrLine? WithoutLabels(OcrLine line, OcrRect p)
    {
        bool fromLeft = line.Bounds.Left < p.Left;
        bool fromRight = line.Bounds.Right > p.Right;
        if (!(fromLeft ^ fromRight) || line.Bounds.Bottom <= p.Top || line.Bounds.Top >= p.Bottom)
        {
            return line;
        }
        var words = fromLeft ? line.Words.OrderBy(w => w.Bounds.Left).ToList() : line.Words.OrderByDescending(w => w.Bounds.Right).ToList();
        double gapLimit = MinGap * line.Bounds.Height;
        var kept = new List<OcrWord>();
        OcrWord? previous = null;
        foreach (OcrWord w in words)
        {
            bool inside = w.Bounds.Left >= p.Left && w.Bounds.Right <= p.Right;
            int gap = previous == null ? 0 : fromLeft ? w.Bounds.Left - previous.Bounds.Right : previous.Bounds.Left - w.Bounds.Right;
            if (inside && gap > gapLimit)
            {
                break;
            }
            kept.Add(w);
            previous = w;
        }
        // A tail with a real word in it (a word of the dictionary, three letters or more) is text with a wide space of a
        // justified line, not a label.
        if (kept.Count == words.Count ||
            words.Skip(kept.Count).Any(w => w.IsFromDictionary && w.Text.Count(char.IsLetter) >= 3))
        {
            return line;
        }
        if (kept.Count == 0)
        {
            return null;
        }
        kept = kept.OrderBy(w => w.Bounds.Left).ToList();
        return LineOf(line, kept);
    }

    internal static OcrPage Split(OcrPage page)
    {
        var blocks = page.Blocks.ToList();
        bool changed = false;
        foreach (OcrBlock picture in page.Blocks.Where(b => IsImage(b.Type)))
        {
            OcrRect p = picture.Bounds;
            // The side of the text: the lines beside the picture are to its left or to its right.
            var beside = blocks.Where(b => IsText(b.Type)).SelectMany(b => b.Paragraphs).SelectMany(x => x.Lines)
                               .Where(l => l.Bounds.Top < p.Bottom && l.Bounds.Bottom > p.Top).ToList();
            int left = beside.Count(l => l.Bounds.Right <= p.Left + 8);
            int right = beside.Count(l => l.Bounds.Left >= p.Right - 8);
            if (left == right)
            {
                continue;
            }
            bool textLeft = left > right;
            int edge = textLeft ? p.Left : p.Right;
            // Only a picture that the text flows around: a line of text near it (above or below) runs over its edge without
            // a gap. A picture in a column of its own has none, and the lines under it are the text of its column.
            bool flowsAround = blocks.Where(b => IsText(b.Type)).SelectMany(b => b.Paragraphs).SelectMany(x => x.Lines).Any(l =>
                l.Bounds.Left < edge && l.Bounds.Right > edge && Cut(l, edge, textLeft) == null &&
                Math.Min(l.Bounds.Right, p.Right) - Math.Max(l.Bounds.Left, p.Left) >= 0.8 * p.Width &&
                (p.Top - l.Bounds.Bottom is >= 0 and var above && above <= 3 * l.Bounds.Height ||
                 l.Bounds.Top - p.Bottom is >= 0 and var below && below <= (CaptionLines + 2) * l.Bounds.Height));
            if (!flowsAround)
            {
                continue;
            }

            // The lines under the picture, from the top: each one goes whole to the caption (it lies under the picture), is cut,
            // or stays (it lies beside). The caption ends at a line that runs across the edge without a gap (the text under
            // both) or after a gap of more than two and a half caption lines (the engine may lose a line).
            var lines = blocks.Where(b => IsText(b.Type)).SelectMany(b => b.Paragraphs).SelectMany(x => x.Lines)
                              .Where(l => l.Bounds.Top >= p.Top && l.Bounds.Bottom > p.Bottom - l.Bounds.Height)
                              .OrderBy(l => l.Bounds.Top).ToList();
            var replace = new Dictionary<OcrLine, OcrLine?>(ReferenceEqualityComparer.Instance);
            var caption = new List<OcrLine>();
            foreach (OcrLine line in lines)
            {
                // Where the line is: its words, without the specks of dirt.
                var real = line.Words.Where(w => w.Text.Any(char.IsLetterOrDigit)).ToList();
                if (real.Count == 0)
                {
                    continue;
                }
                OcrRect b = Union(real.Select(w => w.Bounds));
                int last = caption.Count == 0 ? p.Bottom : caption[^1].Bounds.Top;
                if (b.Top > last + 2.5 * b.Height || b.Top > p.Bottom + CaptionLines * b.Height)
                {
                    break;
                }
                bool under = textLeft ? b.Left >= edge - b.Height : b.Right <= edge + b.Height;
                bool besideOnly = textLeft ? b.Right <= edge : b.Left >= edge;
                if (under)
                {
                    caption.Add(line);
                    replace[line] = null;
                }
                else if (besideOnly)
                {
                    continue;
                }
                else if (Cut(line, edge, textLeft) is var (text, side))
                {
                    caption.Add(side);
                    replace[line] = text;
                }
                else
                {
                    break;
                }
            }
            if (caption.Count == 0)
            {
                continue;
            }
            for (int i = 0; i < blocks.Count; i++)
            {
                OcrBlock block = blocks[i];
                if (!IsText(block.Type) || !block.Paragraphs.SelectMany(x => x.Lines).Any(replace.ContainsKey))
                {
                    continue;
                }
                var paragraphs = new List<OcrParagraph>();
                foreach (OcrParagraph paragraph in block.Paragraphs)
                {
                    var kept = paragraph.Lines.Select(l => replace.TryGetValue(l, out OcrLine? r) ? r : l)
                                              .Where(l => l != null).Select(l => l!).ToList();
                    if (kept.Count > 0)
                    {
                        paragraphs.Add(paragraph with { Bounds = Union(kept.Select(l => l.Bounds)), Lines = kept });
                    }
                }
                // A "table" of the text and the caption side by side is text again.
                blocks[i] = paragraphs.Count == 0
                    ? block with { Paragraphs = paragraphs }
                    : block with
                    {
                        Type = block.Type == PolyBlockType.PT_TABLE ? PolyBlockType.PT_FLOWING_TEXT : block.Type,
                        Bounds = Union(paragraphs.Select(x => x.Bounds)),
                        Paragraphs = paragraphs,
                    };
                changed = true;
            }
            if (caption.Count > 0)
            {
                caption.Sort((a, b) => a.Bounds.Top.CompareTo(b.Bounds.Top));
                OcrRect bounds = Union(caption.Select(l => l.Bounds));
                var paragraph = new OcrParagraph(bounds, ParagraphJustification.JUSTIFICATION_CENTER, false, caption);
                blocks.Insert(blocks.IndexOf(picture) + 1, picture with
                {
                    Type = PolyBlockType.PT_CAPTION_TEXT, Bounds = bounds, Polygon = null, Paragraphs = new[] { paragraph },
                });
            }
        }
        if (!changed)
        {
            return page;
        }
        return page with { Blocks = blocks.Where(b => !IsText(b.Type) || b.Paragraphs.Count > 0).ToList() };
    }

    // Cuts a line that runs across the edge of the picture with a wide gap there: the part on the side of the text (null if
    // there is none) and the part under the picture. Null if the line is not cut.
    private static (OcrLine? Text, OcrLine Side)? Cut(OcrLine line, int edge, bool textLeft)
    {
        double height = line.Bounds.Height;
        // The widest gap between two words near the edge; specks of dirt ("." or "'" alone) do not close a gap.
        var words = line.Words.Where(w => w.Text.Any(char.IsLetterOrDigit)).OrderBy(w => w.Bounds.Left).ToList();
        if (words.Count < 2)
        {
            return null;
        }
        int split = -1;
        int widest = 0;
        for (int i = 1; i < words.Count; i++)
        {
            int from = words[i - 1].Bounds.Right;
            int to = words[i].Bounds.Left;
            if (to - from > widest && from <= edge + height && to >= edge - height)
            {
                widest = to - from;
                split = i;
            }
        }
        if (split < 0 || widest < MinGap * height)
        {
            return null;
        }
        // Every word (the specks too) goes to the side of the gap where its middle is.
        int at = (words[split - 1].Bounds.Right + words[split].Bounds.Left) / 2;
        List<OcrWord> first = line.Words.Where(w => w.Bounds.Left + w.Bounds.Width / 2 < at).ToList();
        List<OcrWord> second = line.Words.Where(w => w.Bounds.Left + w.Bounds.Width / 2 >= at).ToList();
        List<OcrWord> text = textLeft ? first : second;
        List<OcrWord> side = textLeft ? second : first;
        return (text.Count == 0 ? null : LineOf(line, text), LineOf(line, side));
    }

    private static OcrLine LineOf(OcrLine line, List<OcrWord> words)
    {
        OcrRect bounds = Union(words.Select(w => w.Bounds));
        return line with
        {
            Text = string.Join(" ", words.Select(w => w.Text)),
            Bounds = bounds,
            Baseline = new OcrBaseline(new OcrPoint(bounds.Left, line.Baseline.Start.Y), new OcrPoint(bounds.Right, line.Baseline.End.Y)),
            Words = words,
        };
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

    private static bool IsImage(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_IMAGE || type == PolyBlockType.PT_HEADING_IMAGE || type == PolyBlockType.PT_PULLOUT_IMAGE;

    private static bool IsText(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_TEXT || type == PolyBlockType.PT_HEADING_TEXT || type == PolyBlockType.PT_PULLOUT_TEXT ||
        type == PolyBlockType.PT_CAPTION_TEXT || type == PolyBlockType.PT_TABLE || type == PolyBlockType.PT_UNKNOWN;
}
