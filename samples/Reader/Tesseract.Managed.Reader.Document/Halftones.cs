// The photographs and engravings of a page (halftones), found by the page segmentation of Leptonica. The layout analysis of
// the engine often cuts a photograph into pieces, lets a column of text run over it, takes its dark patches for text, or
// misses it. Leptonica finds the halftone regions of a page well: each one becomes one picture, the pieces of pictures of
// the engine in it are dropped, and the "text" that the engine read on it (letters made of the dots of the photograph) is
// removed. The words of the text beside the picture stay, also in the corners of its box.
using System;
using System.Collections.Generic;
using System.Linq;
using Leptonica;
using Tesseract.CCStruct;

namespace Tesseract.Managed.Reader.Document;

internal static class Halftones
{
    // The smallest side of a halftone region that is a picture, in pixels of the page.
    private const int MinSide = 60;

    internal static OcrPage Find(OcrPage page, Func<Pix?> getImage)
    {
        // Only on pages where the engine saw something else than text (rules and specks do not count: a running head with a
        // rule under it is on every page): a page of plain text needs no page image, and reading one takes time.
        if (!page.Blocks.Any(b => !IsText(b.Type) && b.Type is not (PolyBlockType.PT_HORZ_LINE or PolyBlockType.PT_VERT_LINE or PolyBlockType.PT_NOISE)) ||
            page.Width <= 0 || page.Height <= 0 || getImage() is not Pix image)
        {
            return page;
        }
        var halftones = new HalftoneMask(image, (double)page.Width / image.Width, (double)page.Height / image.Height);
        if (halftones.Regions.Count == 0)
        {
            return page;
        }
        SplitByEngine(halftones, page.Blocks);
        var blocks = new List<OcrBlock>();
        foreach (OcrBlock block in page.Blocks)
        {
            if (!IsText(block.Type))
            {
                // A piece of a picture of the engine in a halftone region is replaced by the region.
                if (!halftones.Regions.Any(r => MostlyInside(block.Bounds, r)))
                {
                    blocks.Add(block);
                }
                continue;
            }
            // The words that lie on the halftone (not just in its box: a picture with a round top leaves the corners of its
            // box to the text) are removed, and the lines left without words.
            var paragraphs = new List<OcrParagraph>();
            foreach (OcrParagraph paragraph in block.Paragraphs)
            {
                var lines = new List<OcrLine>();
                foreach (OcrLine line in paragraph.Lines)
                {
                    var words = line.Words.Where(w => !halftones.Covers(w.Bounds)).ToList();
                    if (words.Count == line.Words.Count)
                    {
                        lines.Add(line);
                    }
                    else if (words.Count > 0)
                    {
                        lines.Add(line with
                        {
                            Text = string.Join(" ", words.Select(w => w.Text)), Bounds = Union(words.Select(w => w.Bounds)), Words = words,
                        });
                    }
                }
                if (lines.Count > 0)
                {
                    paragraphs.Add(paragraph with { Bounds = Union(lines.Select(l => l.Bounds)), Lines = lines });
                }
            }
            if (paragraphs.Count > 0)
            {
                blocks.Add(block with { Bounds = Union(paragraphs.Select(p => p.Bounds)), Paragraphs = paragraphs });
            }
        }
        foreach (OcrRect r in halftones.Regions)
        {
            InsertInReadingOrder(blocks, new OcrBlock(PolyBlockType.PT_FLOWING_IMAGE, r, null, default, default, default, 0, Array.Empty<OcrParagraph>()));
        }
        return page with { Blocks = blocks };
    }

    // Two photographs that overlap a little are one region of the mask, and their common box covers the captions beside them.
    // When the engine found two or more pictures in a region that fill well under its box but hold nearly all of its
    // halftone, the pictures of the engine are taken instead. A photograph that the engine found in pieces, or only in part,
    // stays one region: much of its halftone is outside the pieces.
    private static void SplitByEngine(HalftoneMask halftones, IReadOnlyList<OcrBlock> blocks)
    {
        List<OcrRect> regions = halftones.Regions;
        for (int i = regions.Count - 1; i >= 0; i--)
        {
            OcrRect region = regions[i];
            List<OcrRect> pictures = blocks.Where(b => IsPicture(b.Type) && b.Bounds.Width >= MinSide && b.Bounds.Height >= MinSide &&
                                                       MostlyInside(b.Bounds, region))
                                           .Select(b => b.Bounds).ToList();
            if (pictures.Count >= 2 && pictures.Sum(Area) < 0.75 * Area(region) &&
                pictures.Sum(halftones.Count) >= 0.9 * halftones.Count(region))
            {
                regions.RemoveAt(i);
                regions.InsertRange(i, pictures);
            }
        }
    }

    // The halftone mask of a page image and its regions; the boxes are in the pixels of the page that the engine saw.
    private sealed class HalftoneMask
    {
        private readonly Pix? mask_;
        private readonly double toMaskX_;
        private readonly double toMaskY_;

        public HalftoneMask(Pix image, double sx, double sy)
        {
            Pix binary = image.Depth == 1 ? image : image.ConvertTo1(128);
            // The segmentation of Leptonica works at 150 to 200 ppi: a page of a scan is halved.
            int factor = binary.Width >= 1200 ? 2 : 1;
            Pix small = factor == 2 ? binary.ReduceRankBinaryCascade(1, 0, 0, 0) : binary;
            Pix mask = small.GenerateHalftoneMask(out bool found, null);
            if (!found)
            {
                return;
            }
            mask_ = mask;
            toMaskX_ = 1.0 / (factor * sx);
            toMaskY_ = 1.0 / (factor * sy);
            Boxa boxes = mask.ConnCompBB(8);
            var parts = new List<OcrRect>();
            for (int i = 0; i < boxes.Count; i++)
            {
                Box b = boxes.GetBox(i, L.L_CLONE);
                parts.Add(new OcrRect((int)(b.X / toMaskX_), (int)(b.Y / toMaskY_), (int)(b.Width / toMaskX_), (int)(b.Height / toMaskY_)));
            }
            // Parts of one picture (two figures of a drawing) whose boxes overlap or nearly touch are one picture. Two photographs
            // that only touch at a corner are not: their common box would be mostly empty paper, with their captions on it.
            int near = (int)(0.01 * image.Width * sx);
            for (bool merged = true; merged;)
            {
                merged = false;
                for (int i = 0; i < parts.Count && !merged; i++)
                {
                    for (int j = i + 1; j < parts.Count && !merged; j++)
                    {
                        OcrRect a = parts[i];
                        OcrRect c = parts[j];
                        if (a.Left - near < c.Right && c.Left - near < a.Right && a.Top - near < c.Bottom && c.Top - near < a.Bottom &&
                            Area(Union(new[] { a, c })) <= 1.3 * (Area(a) + Area(c)))
                        {
                            parts[i] = Union(new[] { a, c });
                            parts.RemoveAt(j);
                            merged = true;
                        }
                    }
                }
            }
            Regions.AddRange(parts.Where(r => r.Width >= MinSide && r.Height >= MinSide));
        }

        public List<OcrRect> Regions { get; } = new();

        // The pixels of the halftone in the box (in the pixels of the page), counted in the mask.
        public long Count(OcrRect box)
        {
            if (mask_ == null)
            {
                return 0;
            }
            int x = Math.Max(0, (int)(box.Left * toMaskX_));
            int y = Math.Max(0, (int)(box.Top * toMaskY_));
            int w = Math.Min(mask_.Width - x, Math.Max(1, (int)(box.Width * toMaskX_)));
            int h = Math.Min(mask_.Height - y, Math.Max(1, (int)(box.Height * toMaskY_)));
            Pix? clip = w > 0 && h > 0 ? mask_.ClipRectangle(Box.Create(x, y, w, h), out _) : null;
            return clip?.CountPixels(null) ?? 0;
        }

        // Half or more of the box (in the pixels of the page) lies on the halftone.
        public bool Covers(OcrRect box)
        {
            if (mask_ == null || !Regions.Any(r => box.Left < r.Right && r.Left < box.Right && box.Top < r.Bottom && r.Top < box.Bottom))
            {
                return false;
            }
            int x = (int)(box.Left * toMaskX_);
            int y = (int)(box.Top * toMaskY_);
            int w = Math.Max(1, (int)(box.Width * toMaskX_));
            int h = Math.Max(1, (int)(box.Height * toMaskY_));
            Pix? clip = mask_.ClipRectangle(Box.Create(x, y, w, h), out _);
            return clip != null && 2 * clip.CountPixels(null) >= clip.Width * clip.Height;
        }
    }

    // A picture goes into the reading order before the first block that starts below its top and stands under it (not in
    // another column); at the end if there is none.
    internal static void InsertInReadingOrder(List<OcrBlock> blocks, OcrBlock picture)
    {
        OcrRect p = picture.Bounds;
        int at = blocks.FindIndex(b => b.Bounds.Top >= p.Top && b.Bounds.Left < p.Right && p.Left < b.Bounds.Right);
        blocks.Insert(at < 0 ? blocks.Count : at, picture);
    }

    // Half or more of the area of the first rectangle is inside the second.
    private static bool MostlyInside(OcrRect a, OcrRect b)
    {
        long w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        long h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        return w > 0 && h > 0 && 2 * w * h >= (long)a.Width * a.Height;
    }

    private static double Area(OcrRect r) => (double)r.Width * r.Height;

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

    private static bool IsPicture(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_IMAGE || type == PolyBlockType.PT_HEADING_IMAGE || type == PolyBlockType.PT_PULLOUT_IMAGE;

    private static bool IsText(PolyBlockType type) =>
        type == PolyBlockType.PT_FLOWING_TEXT || type == PolyBlockType.PT_HEADING_TEXT || type == PolyBlockType.PT_PULLOUT_TEXT ||
        type == PolyBlockType.PT_CAPTION_TEXT || type == PolyBlockType.PT_VERTICAL_TEXT || type == PolyBlockType.PT_TABLE ||
        type == PolyBlockType.PT_UNKNOWN;
}
