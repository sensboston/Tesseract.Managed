// The analysis of one page: the blocks of the OcrPage tree in reading order become paragraphs, pictures and tables.
// Headings, alignment and indents are decided from the geometry of the lines; the sizes are measured in the pixels of the
// page image and converted with the resolution.
using System;
using System.Collections.Generic;
using System.Linq;
using Leptonica;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

internal static class PageAnalyzer
{
    // The size of the line box of body text when the page gives nothing to measure: 10 pt.
    private const double DefaultBodyPoints = 10.0;

    // A heading is this many times higher than the body lines (the spec: at least 1.35).
    private const double HeadingRatio = 1.35;

    // ... and a level 1 heading this many times.
    private const double TopHeadingRatio = 1.6;

    // One block of the page with the numbers that the later steps need.
    private sealed class Item
    {
        internal Block Block = null!;
        internal OcrParagraph? Source;
        internal PolyBlockType Type;
        internal double LineHeight;
        internal int LineCount;
        internal bool AllBold;
        internal bool IsListItem;
        internal ParagraphJustification Justification;
        internal List<OcrLine> Lines = new List<OcrLine>();
        internal bool Consumed;
    }

    // Below this the resolution of an image is not believed: Tesseract puts 70 when the image has none (a JPEG with an aspect
    // ratio only), and scans are not that coarse.
    private const int MinCredibleDpi = 100;

    // The resolution of the page. When the image does not tell it, it is estimated from the text: the body lines are taken for
    // lines of the usual body size (DefaultBodyPoints), so that the sizes in the exported book are sensible.
    internal static int DpiOf(OcrPage ocr)
    {
        if (ocr.Resolution >= MinCredibleDpi)
        {
            return ocr.Resolution;
        }
        double line = TextUtil.Median(BodyLineHeights(ocr));
        return line > 0 ? Math.Clamp((int)Math.Round(line * 72.0 / DefaultBodyPoints), MinCredibleDpi, 1200) : 300;
    }

    // The line heights (pixels) of the body-like paragraphs (three lines or more) of a page; all lines if there are none.
    internal static List<double> BodyLineHeights(OcrPage ocr)
    {
        var body = new List<double>();
        var all = new List<double>();
        foreach (OcrBlock block in ocr.Blocks)
        {
            if (!IsTextType(block.Type))
            {
                continue;
            }
            foreach (OcrParagraph paragraph in block.Paragraphs)
            {
                foreach (OcrLine line in paragraph.Lines)
                {
                    all.Add(line.Bounds.Height);
                    if (paragraph.Lines.Count >= 3)
                    {
                        body.Add(line.Bounds.Height);
                    }
                }
            }
        }
        return body.Count > 0 ? body : all;
    }

    // The body line height of a book in inches: the median over the body lines of all pages; 0 if there are none.
    internal static double ReferenceInches(IEnumerable<OcrPage> pages)
    {
        var heights = new List<double>();
        foreach (OcrPage ocr in pages)
        {
            double dpi = DpiOf(ocr);
            foreach (double h in BodyLineHeights(ocr))
            {
                heights.Add(h / dpi);
            }
        }
        return TextUtil.Median(heights);
    }

    /// <summary>Analyzes a page.<paramref name="referenceInches"/> is the body line height of the book in inches, 0 for the page's own.</summary>
    internal static Page Analyze(int index, BuilderPage page, BuilderOptions options, double referenceInches = 0)
    {
        Pix? image = null;
        bool imageLoaded = false;
        Func<Pix?> getImage = () =>
        {
            if (!imageLoaded)
            {
                image = page.LoadImage();
                imageLoaded = true;
            }
            return image;
        };
        // The layout of the engine is mended first: the lines that it cut in two (SplitLines), the photographs (Halftones),
        // the drawings that it did not find (HiddenPictures), the labels of drawings and the captions that it joined with
        // the text beside them (BesidePictures).
        OcrPage ocr = BesidePictures.Split(BesidePictures.DropLabels(
            HiddenPictures.Find(Halftones.Find(SplitLines.Join(page.Ocr), getImage), getImage)));
        int dpi = DpiOf(ocr);
        double reference = referenceInches * dpi;
        if (reference <= 0)
        {
            double own = TextUtil.Median(BodyLineHeights(ocr));
            reference = own > 0 ? own : DefaultBodyPoints / 72.0 * dpi * 1.0;
        }

        // Pass 1: one item per paragraph, picture or table.
        var items = new List<Item>();
        foreach (OcrBlock block in ocr.Blocks)
        {
            if (IsTextType(block.Type))
            {
                foreach (OcrParagraph paragraph in block.Paragraphs)
                {
                    Item? item = TextItem(index, block.Type, paragraph);
                    if (item != null)
                    {
                        items.Add(item);
                    }
                }
            }
            else if (block.Type == PolyBlockType.PT_TABLE)
            {
                // A "table" whose words make no grid but read well is text that the engine took for a table (two columns
                // side by side, lines beside a picture); otherwise it stays a picture of the table.
                Item? item = TableItem(index, block, options, ocr, getImage);
                if (item?.Block is Picture && ReadsAsText(block))
                {
                    items.AddRange(block.Paragraphs.Select(p => TextItem(index, PolyBlockType.PT_FLOWING_TEXT, p)).OfType<Item>());
                }
                else if (item != null)
                {
                    items.Add(item);
                }
            }
            else if (IsImageType(block.Type))
            {
                Item? item = PictureItem(index, block.Bounds, options, ocr, getImage, block.Type);
                if (item != null)
                {
                    items.Add(item);
                }
            }
        }

        // Each picture goes into the reading order before the first paragraph that starts below its top and stands under it:
        // the engine (and the pictures found by the steps above) often put a picture in the middle of a page at the end.
        foreach (Item picture in items.Where(t => t.Block is Picture).ToList())
        {
            items.Remove(picture);
            Rect p = picture.Block.Bounds;
            int at = items.FindIndex(t => t.Source != null && t.Source.Bounds.Top >= p.Top &&
                                          t.Source.Bounds.Left < p.Left + p.Width && p.Left < t.Source.Bounds.Right);
            items.Insert(at < 0 ? items.Count : at, picture);
        }

        // Bands: the wide items (a picture across the page, a key under it, a heading over both columns) cut the page into
        // bands from top to bottom; in a band the columns are read as the engine read them. A page of one column keeps its
        // order. The engine reads a wide item that stands between parts of the columns after the first column.
        var body = items.Where(t => t.Source != null && t.LineCount >= 3).Select(t => t.Block.Bounds).ToList();
        if (body.Count > 0)
        {
            int bodyWidth = body.Max(r => r.Left + r.Width) - body.Min(r => r.Left);
            bool Wide(Item t) => !t.Consumed && t.Block.Bounds.Width >= 0.6 * bodyWidth;
            var wide = items.Where(Wide).OrderBy(t => t.Block.Bounds.Top).ToList();
            if (wide.Count > 0 && items.Any(t => !Wide(t) && !t.Consumed && t.LineCount >= 3))
            {
                var ordered = new List<Item>();
                var rest = items.Where(t => !Wide(t)).ToList();
                foreach (Item w in wide)
                {
                    ordered.AddRange(rest.Where(t => t.Block.Bounds.Top < w.Block.Bounds.Top));
                    rest.RemoveAll(t => t.Block.Bounds.Top < w.Block.Bounds.Top);
                    ordered.Add(w);
                }
                ordered.AddRange(rest);
                items = ordered;
            }
        }

        // The extent of the body text, for the alignment.
        double bodyLeft = double.MaxValue;
        double bodyRight = double.MinValue;
        foreach (Item item in items.Where(i => i.Source != null && i.LineCount >= 3))
        {
            bodyLeft = Math.Min(bodyLeft, item.Source!.Bounds.Left);
            bodyRight = Math.Max(bodyRight, item.Source.Bounds.Right);
        }
        if (bodyLeft > bodyRight)
        {
            bodyLeft = 0;
            bodyRight = ocr.Width;
        }

        // Pictures take their captions. Text inside a picture (the labels of a drawing) is a part of the picture.
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Block is Picture)
            {
                Rect b = items[i].Block.Bounds;
                foreach (Item label in items.Where(t => t.Source != null && !t.Consumed && Inside(ToRect(t.Source.Bounds), b)))
                {
                    label.Consumed = true;
                }
                TakeCaption(items, i, reference);
            }
        }

        // The lines over everything else (a running header, a page number) come first, left to right, whatever the order of
        // the engine: it may read a header after the first column.
        double headerLimit = items.Where(t => !t.Consumed && (t.LineCount >= 2 || t.Source == null))
                                  .Select(t => (double)t.Block.Bounds.Top).DefaultIfEmpty(double.MaxValue).Min();
        var header = items.Where(t => !t.Consumed && t.Source != null && t.LineCount == 1 &&
                                      t.Block.Bounds.Top + t.Block.Bounds.Height <= headerLimit + 2)
                          .OrderBy(t => t.Block.Bounds.Left).ToList();
        if (header.Count > 0)
        {
            items = header.Concat(items.Where(t => !header.Contains(t))).ToList();
        }

        // Pass 2: the paragraphs with their styles.
        List<Rect> pictures = items.Where(x => x.Block is Picture).Select(x => x.Block.Bounds).ToList();
        var blocks = new List<Block>();
        for (int i = 0; i < items.Count; i++)
        {
            Item item = items[i];
            if (item.Consumed)
            {
                continue;
            }
            if (item.Source == null)
            {
                blocks.Add(item.Block);
                continue;
            }
            Item? next = null;
            for (int j = i + 1; j < items.Count; j++)
            {
                if (!items[j].Consumed)
                {
                    next = items[j];
                    break;
                }
            }
            // Beside a picture the text column is narrower: it ends at the picture.
            Rect own = ToRect(item.Source.Bounds);
            double left = bodyLeft;
            double right = bodyRight;
            foreach (Rect p in items.Where(x => x.Block is Picture).Select(x => x.Block.Bounds)
                                    .Where(p => p.Top < own.Top + own.Height && p.Top + p.Height > own.Top))
            {
                if (p.Left + p.Width <= own.Left + reference)
                {
                    left = Math.Max(left, p.Left + p.Width);
                }
                else if (p.Left >= own.Left + own.Width - reference)
                {
                    right = Math.Min(right, p.Left);
                }
            }
            blocks.Add(MakeParagraph(index, item, next, ocr, options, reference, left, right, dpi, pictures));
        }

        // Pass 3: the pictures that the text flows around.
        WrapPictures(blocks, bodyLeft, bodyRight);
        return new Page(index, ocr.Width, ocr.Height, dpi, blocks);
    }

    // A picture is wrapped by the text when it is narrow (at most 65% of the text column), stands at one side of the column,
    // has text beside it on the other side and none on its own side, and a body paragraph runs over its width (above, below,
    // or around it). The last test tells a wrapped picture from a picture in one of two columns: there no paragraph spans
    // both columns. A wrapped picture moves before the first paragraph beside it: a reflowed book anchors it there, and the
    // engine often reads the picture after the text that flows around it.
    private static void WrapPictures(List<Block> blocks, double bodyLeft, double bodyRight)
    {
        double column = bodyRight - bodyLeft;
        if (column <= 0)
        {
            return;
        }
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i] is not Picture picture)
            {
                continue;
            }
            Rect p = picture.Bounds;
            double share = Math.Clamp(p.Width / column, 0, 1);
            blocks[i] = picture = picture with { ColumnShare = share };
            double leftGap = p.Left - bodyLeft;
            double rightGap = bodyRight - (p.Left + p.Width);
            Wrap side = leftGap <= rightGap ? Wrap.Left : Wrap.Right;
            if (share > 0.65 || Math.Min(leftGap, rightGap) > 0.15 * column)
            {
                continue;
            }
            bool OnTextSide(Rect t) => side == Wrap.Left ? t.Left + t.Width > p.Left + p.Width : t.Left < p.Left;
            bool OnOwnSide(Rect t) => side == Wrap.Left ? t.Left + t.Width <= p.Left : t.Left >= p.Left + p.Width;
            List<Paragraph> beside = blocks.OfType<Paragraph>()
                .Where(t => Math.Min(t.Bounds.Top + t.Bounds.Height, p.Top + p.Height) - Math.Max(t.Bounds.Top, p.Top) > 0)
                .ToList();
            bool spanned = blocks.OfType<Paragraph>().Any(t =>
                t.Style.HeadingLevel == 0 &&
                Math.Min(t.Bounds.Left + t.Bounds.Width, p.Left + p.Width) - Math.Max(t.Bounds.Left, p.Left) >= 0.8 * p.Width &&
                OnTextSide(t.Bounds) &&
                Math.Abs(t.Bounds.Top + t.Bounds.Height / 2.0 - (p.Top + p.Height / 2.0)) < 1.5 * p.Height);
            if (!spanned || !beside.Any(t => OnTextSide(t.Bounds)) || beside.Any(t => OnOwnSide(t.Bounds)))
            {
                continue;
            }
            picture = picture with { Wrap = side };
            int first = blocks.FindIndex(b => b is Paragraph t && beside.Contains(t) && OnTextSide(t.Bounds));
            blocks.RemoveAt(i);
            if (first >= 0 && first < i)
            {
                blocks.Insert(first, picture);
            }
            else
            {
                blocks.Insert(i, picture);
            }
        }
    }

    private static bool IsTextType(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_TEXT || type == PolyBlockType.PT_HEADING_TEXT ||
        type == PolyBlockType.PT_PULLOUT_TEXT || type == PolyBlockType.PT_VERTICAL_TEXT ||
        type == PolyBlockType.PT_CAPTION_TEXT || type == PolyBlockType.PT_INLINE_EQUATION ||
        type == PolyBlockType.PT_UNKNOWN;

    private static bool IsImageType(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_IMAGE || type == PolyBlockType.PT_HEADING_IMAGE ||
        type == PolyBlockType.PT_PULLOUT_IMAGE || type == PolyBlockType.PT_EQUATION;

    private static Rect ToRect(OcrRect r) => new Rect(r.Left, r.Top, r.Width, r.Height);

    private static bool Overlaps(OcrRect a, OcrRect b) =>
        a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    // Most (80%) of the area of the first rectangle is inside the second.
    private static bool Inside(Rect a, Rect b)
    {
        long w = Math.Min(a.Left + a.Width, b.Left + b.Width) - Math.Max(a.Left, b.Left);
        long h = Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top);
        return w > 0 && h > 0 && w * h >= 0.8 * a.Width * a.Height;
    }

    // An item for a paragraph of the engine; the block is made in pass 2.
    private static Item? TextItem(int index, PolyBlockType type, OcrParagraph paragraph)
    {
        var lines = paragraph.Lines.Where(l => l.Text.Trim().Length > 0).ToList();
        if (lines.Count == 0)
        {
            return null;
        }
        var item = new Item
        {
            Source = paragraph,
            Type = type,
            Lines = lines,
            LineCount = lines.Count,
            LineHeight = TextUtil.Median(lines.Select(l => (double)l.Bounds.Height).ToList()),
            IsListItem = paragraph.IsListItem,
            Justification = paragraph.Justification,
        };
        var words = lines.SelectMany(l => l.Words).Where(w => w.Text.Trim().Length > 0).ToList();
        item.AllBold = words.Count > 0 && words.All(w => w.Font.IsBold);
        item.Block = new Paragraph(index, ToRect(paragraph.Bounds), new ParagraphStyle(0, Alignment.Left, false),
                                   Array.Empty<Span>());
        return item;
    }

    private static Item? TableItem(int index, OcrBlock block, BuilderOptions options, OcrPage ocr, Func<Pix?> getImage)
    {
        var words = block.Paragraphs.SelectMany(p => p.Lines).SelectMany(l => l.Words).ToList();
        IReadOnlyList<IReadOnlyList<string>>? rows = TableBuilder.TryBuild(words);
        if (rows != null)
        {
            return new Item { Block = new Table(index, ToRect(block.Bounds), rows), Type = block.Type };
        }
        // The words do not form a grid: the table stays a picture.
        return PictureItem(index, block.Bounds, options, ocr, getImage, block.Type);
    }

    private static Item? PictureItem(int index, OcrRect bounds, BuilderOptions options, OcrPage ocr, Func<Pix?> getImage,
                                     PolyBlockType type)
    {
        if (bounds.Width < options.MinPictureSide || bounds.Height < options.MinPictureSide)
        {
            return null;
        }
        Pix? pix = getImage();
        if (pix == null)
        {
            return null;
        }
        // The image may be of another size than the one the engine saw (a scaled copy): scale the box.
        double scaleX = ocr.Width > 0 ? (double)pix.Width / ocr.Width : 1.0;
        double scaleY = ocr.Height > 0 ? (double)pix.Height / ocr.Height : 1.0;
        int x = (int)Math.Round(bounds.Left * scaleX);
        int y = (int)Math.Round(bounds.Top * scaleY);
        int w = Math.Max(1, (int)Math.Round(bounds.Width * scaleX));
        int h = Math.Max(1, (int)Math.Round(bounds.Height * scaleY));
        Pix? clip = pix.ClipRectangle(Box.Create(x, y, w, h), out _);
        if (clip == null)
        {
            return null;
        }
        // The words of the text that runs into the box of the picture (a picture with a round top leaves its corners to the
        // text) are painted out with white: the lines that have a real word (two letters or more) outside the picture. The
        // other lines in the picture are its labels and stay.
        foreach (OcrLine line in ocr.Blocks.Where(b => IsTextType(b.Type)).SelectMany(b => b.Paragraphs).SelectMany(p => p.Lines)
                                    .Where(l => Overlaps(l.Bounds, bounds) &&
                                                l.Words.Any(w => w.Text.Count(char.IsLetter) >= 2 && !Overlaps(w.Bounds, bounds))))
        {
            foreach (OcrWord word in line.Words.Where(word => Overlaps(word.Bounds, bounds)))
            {
                int pad = Math.Max(1, (int)(word.Bounds.Height * 0.15 * scaleY));
                Box box = Box.Create((int)Math.Round(word.Bounds.Left * scaleX) - x - pad, (int)Math.Round(word.Bounds.Top * scaleY) - y - pad,
                                     (int)Math.Round(word.Bounds.Width * scaleX) + 2 * pad, (int)Math.Round(word.Bounds.Height * scaleY) + 2 * pad);
                // White is all bits set, except in a 1 bpp image, where it is 0.
                if (clip.Depth == 1)
                {
                    clip.ClearInRect(box);
                }
                else
                {
                    clip.SetInRect(box);
                }
            }
        }
        byte[] png = Pix.WriteMem(clip, L.IFF_PNG);
        return new Item
        {
            Block = new Picture(index, ToRect(bounds), png, clip.Width, clip.Height, null),
            Type = type,
        };
    }

    // A caption of a picture: the paragraph just below (or above) that is a caption block, or starts with a caption word,
    // is short, and lies within a couple of body lines of the picture, over the same columns.
    private static void TakeCaption(List<Item> items, int pictureIndex, double reference)
    {
        var picture = (Picture)items[pictureIndex].Block;
        // A caption under the picture, which may be in pieces on one row ("From a Photo. by]  MR. W. G. GRACE AT 22.
        // [Midwinter & Co."): the short lines right under it and within its width that look like a caption, left to right.
        Rect pb = picture.Bounds;
        bool Below(Item t)
        {
            Rect c = ToRect(t.Source!.Bounds);
            double mid = c.Left + c.Width / 2.0;
            return t.LineCount <= (t.Type == PolyBlockType.PT_CAPTION_TEXT ? 8 : 2) &&
                   c.Top >= pb.Top + pb.Height - reference && c.Top <= pb.Top + pb.Height + 2.5 * reference &&
                   mid >= pb.Left - reference && mid <= pb.Left + pb.Width + reference && c.Width <= pb.Width + 2 * reference;
        }
        var near = items.Where(t => t.Source != null && !t.Consumed && Below(t)).ToList();
        var under = near.Where(LooksLikeCaption).ToList();
        // The other pieces of the caption row ("Photo. by]") go with it.
        under.AddRange(near.Where(t => !under.Contains(t) && under.Any(u =>
            Math.Min(u.Source!.Bounds.Bottom, t.Source!.Bounds.Bottom) - Math.Max(u.Source.Bounds.Top, t.Source.Bounds.Top) >
            0.5 * Math.Min(u.Source.Bounds.Height, t.Source.Bounds.Height))));
        under = under.OrderBy(t => t.Source!.Bounds.Top / Math.Max(1, (int)reference)).ThenBy(t => t.Source!.Bounds.Left).ToList();
        if (under.Count > 0)
        {
            items[pictureIndex].Block = picture with
            {
                Caption = string.Join(" ", under.SelectMany(t => t.Lines).Select(l => l.Text.Trim())),
            };
            under.ForEach(t => t.Consumed = true);
            return;
        }
        foreach (int candidate in new[] { pictureIndex + 1, pictureIndex - 1 })
        {
            if (candidate < 0 || candidate >= items.Count)
            {
                continue;
            }
            Item item = items[candidate];
            // A caption block may be longer: the lines cut off under a picture (BesidePictures).
            if (item.Source == null || item.Consumed || item.LineCount > (item.Type == PolyBlockType.PT_CAPTION_TEXT ? 8 : 4))
            {
                continue;
            }
            string text = string.Join(" ", item.Lines.Select(l => l.Text.Trim()));
            bool captionLike = item.Type == PolyBlockType.PT_CAPTION_TEXT || HasCaptionWord(text);
            if (!captionLike)
            {
                continue;
            }
            Rect b = picture.Bounds;
            Rect c = ToRect(item.Source.Bounds);
            int gap = c.Top >= b.Top ? c.Top - (b.Top + b.Height) : b.Top - (c.Top + c.Height);
            int overlap = Math.Min(b.Left + b.Width, c.Left + c.Width) - Math.Max(b.Left, c.Left);
            int narrower = Math.Min(b.Width, c.Width);
            if (gap > 2.5 * reference || overlap < 0.4 * narrower)
            {
                continue;
            }
            items[pictureIndex].Block = picture with { Caption = text };
            item.Consumed = true;
            return;
        }
    }

    // A caption block of the engine or of BesidePictures, a caption word, or a line in capitals.
    private static bool LooksLikeCaption(Item item)
    {
        string text = string.Join(" ", item.Lines.Select(l => l.Text.Trim()));
        int letters = text.Count(char.IsLetter);
        return item.Type == PolyBlockType.PT_CAPTION_TEXT || HasCaptionWord(text) ||
               (letters >= 4 && text.Count(char.IsUpper) >= 0.7 * letters);
    }

    // The words of a block read well: most of them are in the dictionary or have a good confidence.
    private static bool ReadsAsText(OcrBlock block)
    {
        var words = block.Paragraphs.SelectMany(p => p.Lines).SelectMany(l => l.Words).Where(w => w.Text.Any(char.IsLetter)).ToList();
        return words.Count >= 3 && words.Count(w => w.IsFromDictionary || w.Confidence >= 80) >= 0.6 * words.Count;
    }

    private static readonly string[] CaptionWords =
    {
        "figure", "fig.", "fig ", "picture", "photo", "image", "abb.", "abbildung", "рис.", "рис ", "рисунок", "фото",
        "figura", "figure ", "illustration", "plate",
    };

    private static bool HasCaptionWord(string text)
    {
        string lower = text.TrimStart().ToLowerInvariant();
        return CaptionWords.Any(w => lower.StartsWith(w, StringComparison.Ordinal));
    }

    // Pass 2 for a paragraph: spans, style, heading level.
    private static Block MakeParagraph(int index, Item item, Item? next, OcrPage ocr, BuilderOptions options, double reference,
                                       double bodyLeft, double bodyRight, int dpi, List<Rect> pictures)
    {
        OcrParagraph source = item.Source!;
        double ratio = reference > 0 ? item.LineHeight / reference : 1.0;
        double sizePt = Math.Round(item.LineHeight * 72.0 / dpi * 2.0) / 2.0;
        if (Math.Abs(ratio - 1.0) < 0.12)
        {
            sizePt = Math.Round(reference * 72.0 / dpi * 2.0) / 2.0;
        }
        IReadOnlyList<Span> spans = BuildSpans(item.Lines, (float)sizePt, options.Dehyphenate);

        Alignment alignment = AlignmentOf(item, bodyLeft, bodyRight, pictures);
        string text = TextUtil.PlainText(spans).Trim();
        int heading = HeadingLevel(item, next, ratio, alignment, text, bodyLeft, bodyRight);
        bool indent = heading == 0 && alignment != Alignment.Center && FirstLineIndented(item);
        if (heading > 0)
        {
            alignment = alignment == Alignment.Justify ? Alignment.Left : alignment;
        }
        // The boxes of the lines by their words (the specks of dirt that the engine makes words of left out).
        var lines = item.Lines.Select(l => l.Words.Where(w => w.Text.Any(char.IsLetterOrDigit)).Select(w => ToRect(w.Bounds)).ToList())
                              .Where(w => w.Count > 0)
                              .Select(w => Rect.FromEdges(w.Min(r => r.Left), w.Min(r => r.Top), w.Max(r => r.Left + r.Width), w.Max(r => r.Top + r.Height)))
                              .ToList();
        return new Paragraph(index, ToRect(source.Bounds), new ParagraphStyle(heading, alignment, indent), spans, lines);
    }

    // The words of the lines as spans of equal formatting. A hyphen at the end of a line that cuts a word is removed when the
    // next line goes on with a lower case letter.
    internal static IReadOnlyList<Span> BuildSpans(IReadOnlyList<OcrLine> lines, float sizePt, bool dehyphenate)
    {
        var pieces = new List<Span>();
        for (int li = 0; li < lines.Count; li++)
        {
            OcrLine line = lines[li];
            var words = line.Words.Where(w => w.Text.Trim().Length > 0).ToList();
            if (words.Count == 0)
            {
                pieces.Add(new Span(line.Text.Trim() + (li + 1 < lines.Count ? " " : string.Empty), false, false, sizePt, null));
                continue;
            }
            for (int wi = 0; wi < words.Count; wi++)
            {
                OcrWord word = words[wi];
                string wordText = word.Text.Trim();
                bool last = wi == words.Count - 1;
                bool separator = !last;
                if (last && li + 1 < lines.Count)
                {
                    separator = true;
                    OcrLine nextLine = lines[li + 1];
                    OcrWord? nextFirst = nextLine.Words.FirstOrDefault(w => w.Text.Trim().Length > 0);
                    string nextText = nextFirst != null ? nextFirst.Text.Trim() : nextLine.Text.Trim();
                    if (dehyphenate && TextUtil.EndsWithWordHyphen(wordText) && TextUtil.StartsLower(nextText))
                    {
                        wordText = wordText.Substring(0, wordText.Length - 1);
                        separator = false;
                    }
                }
                string? language = string.IsNullOrEmpty(word.Language) ? null : word.Language;
                pieces.Add(new Span(separator ? wordText + " " : wordText, word.Font.IsBold, word.Font.IsItalic, sizePt, language));
            }
        }
        return TextUtil.Merge(pieces);
    }

    // The edges of a line are measured from the edges of its column: beside a picture the column ends at the picture, so the
    // lines of a paragraph that flows around a picture are still flush with their column.
    private static Alignment AlignmentOf(Item item, double bodyLeft, double bodyRight, List<Rect> pictures)
    {
        List<OcrLine> lines = item.Lines;
        double h = Math.Max(1, item.LineHeight);
        double bodyWidth = Math.Max(1, bodyRight - bodyLeft);
        double bodyMid = (bodyLeft + bodyRight) / 2;
        if (lines.Count == 1)
        {
            OcrRect b = lines[0].Bounds;
            double mid = (b.Left + b.Right) / 2.0;
            if (b.Width < 0.85 * bodyWidth && Math.Abs(mid - bodyMid) < 0.035 * bodyWidth &&
                b.Left - bodyLeft > 0.04 * bodyWidth)
            {
                return Alignment.Center;
            }
            // A short line against the right edge is judged by the engine only: in a column layout it may be a column's line.
            // Beside a picture it is a line of the text that flows around it.
            bool besidePicture = pictures.Any(p => p.Top < b.Bottom && p.Top + p.Height > b.Top &&
                                                   (p.Left + p.Width <= b.Left + h || p.Left >= b.Right - h));
            if (item.Justification == ParagraphJustification.JUSTIFICATION_RIGHT && !besidePicture)
            {
                return Alignment.Right;
            }
            return Alignment.Left;
        }

        // The lines beside a picture (at their left or right) are moved by the difference between their common edge and the
        // edge of the other lines, so that the column beside the picture counts as flush.
        bool PictureLeft(OcrLine l) => pictures.Any(p => p.Top < l.Bounds.Bottom && p.Top + p.Height > l.Bounds.Top &&
                                                         p.Left + p.Width <= l.Bounds.Left + h);
        bool PictureRight(OcrLine l) => pictures.Any(p => p.Top < l.Bounds.Bottom && p.Top + p.Height > l.Bounds.Top &&
                                                          p.Left >= l.Bounds.Right - h);
        var rest = lines.Skip(1).ToList();
        double leftShift = rest.Any(PictureLeft) && rest.Any(l => !PictureLeft(l))
            ? rest.Where(PictureLeft).Min(l => l.Bounds.Left) - rest.Where(l => !PictureLeft(l)).Min(l => l.Bounds.Left) : 0;
        double rightShift = lines.Any(PictureRight) && lines.Any(l => !PictureRight(l))
            ? lines.Where(l => !PictureRight(l)).Max(l => l.Bounds.Right) - lines.Where(PictureRight).Max(l => l.Bounds.Right) : 0;
        double LeftOf(OcrLine l) => l.Bounds.Left - (PictureLeft(l) ? leftShift : 0);
        double RightOf(OcrLine l) => l.Bounds.Right + (PictureRight(l) ? rightShift : 0);

        // The first line may be indented, so the left edge is judged by the other lines.
        var others = lines.Skip(1).ToList();
        double left = others.Min(LeftOf);
        double right = lines.Max(RightOf);
        bool leftAligned = others.All(l => LeftOf(l) - left <= 0.6 * h);
        // Lines except the last one reach the right edge.
        var inner = lines.Take(lines.Count - 1).ToList();
        bool rightFlush = inner.All(l => right - RightOf(l) <= 0.6 * h);
        if (leftAligned && rightFlush && lines.Count >= 3)
        {
            return Alignment.Justify;
        }
        if (leftAligned)
        {
            return Alignment.Left;
        }
        double minMid = lines.Min(l => (l.Bounds.Left + l.Bounds.Right) / 2.0);
        double maxMid = lines.Max(l => (l.Bounds.Left + l.Bounds.Right) / 2.0);
        if (maxMid - minMid <= 1.0 * h)
        {
            return Alignment.Center;
        }
        double minRight = lines.Min(l => l.Bounds.Right);
        if (right - minRight <= 0.6 * h)
        {
            return Alignment.Right;
        }
        return Alignment.Left;
    }

    private static bool FirstLineIndented(Item item)
    {
        if (item.Lines.Count < 2)
        {
            return false;
        }
        double h = Math.Max(1, item.LineHeight);
        double first = item.Lines[0].Bounds.Left;
        double others = TextUtil.Median(item.Lines.Skip(1).Select(l => (double)l.Bounds.Left).ToList());
        double indent = first - others;
        return indent > 0.5 * h && indent < 5 * h;
    }

    // The heading level by the size of the lines (the spec: 1.35 times the body or more), or by the look of a heading: a short
    // centered line above body text, or a short line that is all bold.
    private static int HeadingLevel(Item item, Item? next, double ratio, Alignment alignment, string text, double bodyLeft,
                                    double bodyRight)
    {
        // A paragraph that goes on with a lower case letter continues the text before it (a tall speck of dirt can make its
        // lines look big).
        if (item.IsListItem || text.Length == 0 || TextUtil.StartsLower(text))
        {
            return 0;
        }
        bool nextIsBody = next != null && next.Source != null;
        bool shortText = item.LineCount <= 3 && text.Length <= 160;
        if (ratio >= HeadingRatio && item.LineCount <= 4 && text.Length <= 200)
        {
            return ratio >= TopHeadingRatio ? 1 : 2;
        }
        if (shortText && item.LineCount <= 2 && alignment == Alignment.Center && nextIsBody && ratio >= 1.1 &&
            !TextUtil.EndsSentence(text))
        {
            return ratio >= 1.25 ? 2 : 3;
        }
        if (item.LineCount == 1 && item.AllBold && text.Length <= 100 && nextIsBody && !TextUtil.EndsSentence(text))
        {
            return 3;
        }
        if (item.Type == PolyBlockType.PT_HEADING_TEXT && item.LineCount <= 2 && ratio >= 1.15 && !TextUtil.EndsSentence(text))
        {
            return 3;
        }
        return 0;
    }
}
